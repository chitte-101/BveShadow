using System;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// BVE のキーの通知 (InputManager の KeyDown・KeyUp) を購読して、ATS キーの押し始めを KeyEdgeTracker に渡します (車両の仕様 9.3)。
    /// <list type="bullet">
    /// <item>通知の型 (Mackoy.Bvets.InputEventHandler と InputEventArgs) は BVE 同梱の Mackoy.IInputDevice.dll にあり、BveShadow は参照していません。
    /// そのため受け口は、TS HUD の InputWatcher と同じく反射と式木で組み立てます。受け口は通知の Axis と Value を読んで KeyEdgeTracker を呼ぶだけで、確保しません。</item>
    /// <item>ATS キーは Axis = −2、Value = 0〜15 (S, A1, A2, B1, B2, C1, C2, D, E, F, G, H, I, J, K, L の順) で届きます。キーボードも入力機器のボタンも同じ通知を通るので、
    /// 利用者のキーの割り当てと TS マスコンなどのボタンにもそのまま従います。BVE の画面が手前に無いときのキーは届きません。</item>
    /// <item>キーを送ったり、プラグインへの通知を横取りしたりはしません (車両の仕様 9.5)。</item>
    /// </list>
    /// キーで数える指定 (VehicleLightState.NeedsKeys) のある車両を開いたときだけ <see cref="Start"/> で購読し、シナリオを閉じたら <see cref="Dispose"/> で外します。
    /// BveEx の型を持たないので、試験では同じ形の偽の通知で確かめます。
    /// </summary>
    public sealed class AtsKeyWatcher : IDisposable
    {
        /// <summary>ATS キーの通知の軸 (InputEventArgs.Axis) です。</summary>
        public const int AtsAxis = -2;

        private readonly KeyEdgeTracker keys;
        private object source;
        private EventInfo downEvent;
        private EventInfo upEvent;
        private Delegate downHandler;
        private Delegate upHandler;

        private AtsKeyWatcher(KeyEdgeTracker keys)
        {
            this.keys = keys;
        }

        /// <summary>購読しているかどうかです。</summary>
        public bool IsWatching => downHandler != null;

        /// <summary>
        /// manager (BveTypes の InputManager) の KeyDown と KeyUp を購読し、ATS キーの押し始めと離したことを keys に渡します。
        /// 購読できなければ null を返し、error に理由を書きます (キーで数える値は Initial のままになります。車両の仕様 7.5)。
        /// </summary>
        public static AtsKeyWatcher Start(object manager, KeyEdgeTracker keys, out string error)
        {
            error = null;
            if (keys is null) throw new ArgumentNullException(nameof(keys));
            if (manager is null)
            {
                error = "キーの通知の受け口 (InputManager) が取れません";
                return null;
            }

            var watcher = new AtsKeyWatcher(keys);
            try
            {
                Type type = manager.GetType();
                EventInfo down = type.GetEvent("KeyDown", BindingFlags.Instance | BindingFlags.Public);
                EventInfo up = type.GetEvent("KeyUp", BindingFlags.Instance | BindingFlags.Public);
                if (down is null || up is null)
                {
                    error = "InputManager に KeyDown・KeyUp がありません";
                    return null;
                }
                Delegate downHandler = CreateHandler(down, watcher, nameof(OnKeyDown));
                Delegate upHandler = CreateHandler(up, watcher, nameof(OnKeyUp));

                watcher.source = manager;
                down.AddEventHandler(manager, downHandler);
                watcher.downEvent = down;
                watcher.downHandler = downHandler;
                up.AddEventHandler(manager, upHandler);
                watcher.upEvent = up;
                watcher.upHandler = upHandler;
                return watcher;
            }
            catch (Exception ex)
            {
                // 片方だけ入ったときも、入れた方を外します。
                watcher.Dispose();
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                error = inner.GetType().Name + ": " + inner.Message;
                return null;
            }
        }

        /// <summary>購読を外します。何度呼んでも構いません。</summary>
        public void Dispose()
        {
            object manager = source;
            if (manager != null && downEvent != null && downHandler != null)
            {
                try { downEvent.RemoveEventHandler(manager, downHandler); }
                catch (Exception) { }
            }
            if (manager != null && upEvent != null && upHandler != null)
            {
                try { upEvent.RemoveEventHandler(manager, upHandler); }
                catch (Exception) { }
            }
            source = null;
            downEvent = null;
            upEvent = null;
            downHandler = null;
            upHandler = null;
        }

        private void OnKeyDown(int axis, int value)
        {
            if (axis == AtsAxis) keys.KeyDown(value);
        }

        private void OnKeyUp(int axis, int value)
        {
            if (axis == AtsAxis) keys.KeyUp(value);
        }

        /// <summary>
        /// 通知の型 (sender, e) の受け口を作ります: (sender, e) => { try { if (e != null) watcher.method(e.Axis, e.Value); } catch (Exception) { } }。
        /// Axis と Value は、プロパティでもフィールドでも、int に直せる型なら読みます。
        /// 受け口は BVE のキーの処理の中で呼ばれるので、例外は外へ出しません (読めなかった押し始めは数えません)。
        /// </summary>
        private static Delegate CreateHandler(EventInfo info, AtsKeyWatcher watcher, string methodName)
        {
            Type handlerType = info.EventHandlerType;
            MethodInfo invoke = handlerType?.GetMethod("Invoke");
            ParameterInfo[] parameters = invoke?.GetParameters();
            if (parameters is null || parameters.Length != 2 || invoke.ReturnType != typeof(void))
                throw new NotSupportedException($"{info.Name} の通知の形 ({handlerType}) が思っていたものと違います。");

            ParameterExpression sender = Expression.Parameter(parameters[0].ParameterType, "sender");
            ParameterExpression args = Expression.Parameter(parameters[1].ParameterType, "e");
            MethodInfo target = typeof(AtsKeyWatcher).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Expression call = Expression.Call(Expression.Constant(watcher), target, ReadInt(args, "Axis"), ReadInt(args, "Value"));
            Expression body = args.Type.IsValueType ? call : Expression.IfThen(Expression.NotEqual(args, Expression.Constant(null, args.Type)), call);
            Expression guarded = Expression.TryCatch(Expression.Block(typeof(void), body), Expression.Catch(typeof(Exception), Expression.Empty()));
            return Expression.Lambda(handlerType, guarded, sender, args).Compile();
        }

        private static Expression ReadInt(Expression args, string name)
        {
            Expression member = Expression.PropertyOrField(args, name);
            return member.Type == typeof(int) ? member : Expression.Convert(member, typeof(int));
        }

        // ---- 物理キーの名前 (ログに使います) -------------------------------------------------

        /// <summary>
        /// BVE の設定 (IBveHacker.Preferences。型は Mackoy.Bvets.Preferences) の KeyAssignment.Ats (ATS キーごとの仮想キーコードの配列) を反射で読みます。
        /// 読めなければ null です。ログに「ATS L (0 キー)」と出すのに使うだけで、キーの判定には使いません。
        /// </summary>
        public static int[] ReadAtsKeyCodes(object preferences)
        {
            try
            {
                object assignment = ReadMember(preferences, "KeyAssignment");
                return ReadMember(assignment, "Ats") as int[];
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static object ReadMember(object target, string name)
        {
            if (target is null) return null;
            Type type = target.GetType();
            PropertyInfo property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(target, null);
            FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            return field?.GetValue(target);
        }

        /// <summary>
        /// ATS キー atsKey の名前です。codes (KeyAssignment.Ats) にそのキーの割り当てがあれば、物理キーの名前を添えます (例「ATS L (0 キー)」)。
        /// </summary>
        public static string Describe(int atsKey, int[] codes)
        {
            string name = atsKey >= 0 && atsKey < VehicleProfileCompiler.AtsKeyNames.Length
                ? VehicleProfileCompiler.AtsKeyNames[atsKey]
                : atsKey.ToString(CultureInfo.InvariantCulture);
            string physical = codes != null && atsKey >= 0 && atsKey < codes.Length ? KeyName(codes[atsKey]) : null;
            return physical is null ? "ATS " + name : $"ATS {name} ({physical} キー)";
        }

        /// <summary>Windows の仮想キーコードの名前です (「0」「Space」「テンキー 5」「F1」など)。分からないコード (0 を含む) は null です。</summary>
        public static string KeyName(int code)
        {
            if (code >= 0x30 && code <= 0x39) return ((char)code).ToString();
            if (code >= 0x41 && code <= 0x5A) return ((char)code).ToString();
            if (code >= 0x60 && code <= 0x69) return "テンキー " + (code - 0x60).ToString(CultureInfo.InvariantCulture);
            if (code >= 0x70 && code <= 0x87) return "F" + (code - 0x6F).ToString(CultureInfo.InvariantCulture);
            switch (code)
            {
                case 0x08: return "BackSpace";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x20: return "Space";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "←";
                case 0x26: return "↑";
                case 0x27: return "→";
                case 0x28: return "↓";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x6A: return "テンキー *";
                case 0x6B: return "テンキー +";
                case 0x6D: return "テンキー -";
                case 0x6E: return "テンキー .";
                case 0x6F: return "テンキー /";
                case 0xBA: return ":";
                case 0xBB: return ";";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "/";
                case 0xC0: return "@";
                case 0xDB: return "[";
                case 0xDC: return "\\";
                case 0xDD: return "]";
                case 0xDE: return "^";
                case 0xE2: return "_";
                default: return null;
            }
        }
    }
}
