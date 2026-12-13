using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

using SlimDX.Direct3D9;

using BveShadow.Rendering;

using BoundingSphere = BveShadow.Core.BoundingSphere;
using ShadowSettings = BveShadow.Core.ShadowSettings;
using NVector3 = System.Numerics.Vector3;

namespace ShadowBench
{
    /// <summary>
    /// 本体の内部 (private の物や、版によって形が変わる物) に触る所を、ここに集めます。
    /// ab.ps1 は、比べる元 (A、たとえば 4a8441b) のソースにも今の測定道具のソースを組み合わせてビルドします。
    /// そのため測定道具は、4a8441b とそれより後のすべての版でビルドできなければなりません。
    /// 決まり: 4a8441b に無い名前や、あとで形が変わりうる名前は、ほかのファイルから直に書かず、ここで名前から探します。
    /// 見つからない数は NaN にし、測定は続けます。
    /// </summary>
    internal static class BenchAccess
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>名前で探して見つからなかった物などの、気づいたことです。report.json の accessNotes に書きます。</summary>
        public static readonly List<string> Notes = new List<string>();

        private static void Note(string text)
        {
            if (Notes.Contains(text)) return;
            Notes.Add(text);
            Console.Error.WriteLine(text);
        }

        // ---- FrameRecorder の記録 ----

        /// <summary>
        /// FrameRecorder が 1 フレームの記録をためる入れ物を返します。4a8441b では private な List&lt;DrawRecord&gt; Records です。
        /// 配列と件数 (DrawRecord[] と int) に変わった版でも、同じように足せます。
        /// </summary>
        public static RecordSink Records(FrameRecorder recorder)
        {
            FieldInfo field = typeof(FrameRecorder).GetField("Records", AnyInstance);
            if (field != null && field.FieldType != typeof(List<DrawRecord>) && field.FieldType != typeof(DrawRecord[])) field = null;
            if (field is null)
            {
                foreach (FieldInfo f in typeof(FrameRecorder).GetFields(AnyInstance))
                {
                    if (f.FieldType != typeof(List<DrawRecord>) && f.FieldType != typeof(DrawRecord[])) continue;
                    field = f;
                    break;
                }
            }
            if (field is null) throw new MissingFieldException("FrameRecorder の記録 (List<DrawRecord> または DrawRecord[]) が見つかりません。BenchAccess.Records を直してください。");
            if (field.FieldType == typeof(List<DrawRecord>)) return new RecordSink((List<DrawRecord>)field.GetValue(recorder));

            MemberInfo count = null;
            foreach (string name in new[] { "RecordCount", "RecordsCount", "Count" })
            {
                count = FindMember(typeof(FrameRecorder), name, typeof(int));
                if (count != null) break;
            }
            if (count is null) throw new MissingFieldException("FrameRecorder の記録の件数 (RecordCount) が見つかりません。BenchAccess.Records を直してください。");
            Note("FrameRecorder の記録は配列 (" + field.Name + ") と件数 (" + count.Name + ") で持つ形でした。");
            return new RecordSink(recorder, Getter<FrameRecorder, DrawRecord[]>(field), Setter<FrameRecorder, DrawRecord[]>(field),
                Getter<FrameRecorder, int>(count), Setter<FrameRecorder, int>(count));
        }

        // ---- ModelInfo を自分の Mesh から作る ----

        private static readonly ConstructorInfo ModelInfoConstructor = FindModelInfoConstructor();

        private static ConstructorInfo FindModelInfoConstructor()
        {
            ConstructorInfo best = null;
            foreach (ConstructorInfo c in typeof(ModelInfo).GetConstructors(AnyInstance))
                if (best is null || c.GetParameters().Length > best.GetParameters().Length) best = c;
            return best;
        }

        /// <summary>
        /// BVE のモデルからではなく、自分で作った Mesh から ModelInfo を作ります。ModelInfo.Create は BveTypes の Model を要るので使えません。
        /// private なコンストラクター (4a8441b では引数 9 個) の引数を名前で埋めるので、引数が増えても名前が同じなら動きます。
        /// 分からない名前の引数は既定値にし、そのことを Notes に書きます。
        /// </summary>
        public static ModelInfo CreateModelInfo(Mesh mesh, SubsetInfo[] subsets, BoundingSphere localBounds, NVector3 localMin, NVector3 localMax,
            bool hasNormal, bool hasUv, bool skipped)
        {
            if (ModelInfoConstructor is null) throw new MissingMethodException("ModelInfo のコンストラクターが見つかりません。BenchAccess.CreateModelInfo を直してください。");
            ParameterInfo[] parameters = ModelInfoConstructor.GetParameters();
            var args = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                switch (parameters[i].Name)
                {
                    case "mesh": args[i] = mesh; break;
                    case "subsets": args[i] = subsets; break;
                    case "fakeShadows": args[i] = new SubsetInfo[0]; break;
                    case "localBounds": args[i] = localBounds; break;
                    case "localMin": args[i] = localMin; break;
                    case "localMax": args[i] = localMax; break;
                    case "hasNormal": args[i] = hasNormal; break;
                    case "hasUv": args[i] = hasUv; break;
                    case "skipped": args[i] = skipped; break;
                    default:
                        Type type = parameters[i].ParameterType;
                        args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : type.IsValueType ? Activator.CreateInstance(type) : null;
                        Note("ModelInfo の引数「" + parameters[i].Name + "」は分からないので既定値にしました。BenchAccess.CreateModelInfo に足してください。");
                        break;
                }
            }
            return (ModelInfo)ModelInfoConstructor.Invoke(args);
        }

        private static readonly MethodInfo HasTransparentTexelsMethod = FindTextureHelper("HasTransparentTexels");
        private static readonly MethodInfo MeasureTextureMethod = FindTextureHelper("MeasureTexture");

        private static MethodInfo FindTextureHelper(string name)
        {
            foreach (MethodInfo method in typeof(ModelInfo).GetMethods(AnyStatic))
            {
                if (method.Name != name) continue;
                ParameterInfo[] p = method.GetParameters();
                if (p.Length >= 1 && p[0].ParameterType == typeof(Texture)) return method;
            }
            return null;
        }

        private static object InvokeTextureHelper(MethodInfo method, Texture texture)
        {
            ParameterInfo[] p = method.GetParameters();
            var args = new object[p.Length];
            args[0] = texture;
            for (int i = 1; i < p.Length; i++)
                args[i] = p[i].HasDefaultValue ? p[i].DefaultValue : p[i].ParameterType.IsValueType ? Activator.CreateInstance(p[i].ParameterType) : null;
            return method.Invoke(null, args);
        }

        /// <summary>本体と同じ判定で、テクスチャに抜け (アルファ 0 の画素) があるかを調べます。見つからない版では偽にします。</summary>
        public static bool HasTransparentTexels(Texture texture)
        {
            if (HasTransparentTexelsMethod is null)
            {
                Note("ModelInfo.HasTransparentTexels が見つからないので、抜きのあるテクスチャも不透明として扱いました。");
                return false;
            }
            return (bool)InvokeTextureHelper(HasTransparentTexelsMethod, texture);
        }

        /// <summary>本体と同じ判定で、テクスチャの形 (抜きの割合など) を測ります。見つからない版では既定値にします。</summary>
        public static TextureShape MeasureTexture(Texture texture)
        {
            if (MeasureTextureMethod is null)
            {
                Note("ModelInfo.MeasureTexture が見つからないので、テクスチャの形を既定値にしました。");
                return default(TextureShape);
            }
            return (TextureShape)InvokeTextureHelper(MeasureTextureMethod, texture);
        }

        // ---- ShadowRenderer の数 (描画の回数など) ----

        /// <summary>
        /// Last で始まる数のほかに、記録したい ShadowRenderer の数の名前です。「Probe.ReadCount」のように点でたどれます。
        /// あとの版で増えた数を測るときは、ここに名前を足します (無い版では NaN になります)。
        /// 日の入りの前後の暗さを確かめるため、SunProbe の地上の割合と、地下・夜の度合いと、求めた太陽の高さを記録します。
        /// </summary>
        private static readonly string[] ExtraCounterNames =
        {
            "ProbeAbove", "Probe.AboveGround", "Probe.CoveredAbove", "UndergroundFactor", "SceneNightFactor", "LastSunElevation",
        };

        /// <summary>
        /// ShadowRenderer の、名前が Last で始まる数 (int、long、float、double、bool) と ExtraCounterNames を、名前の順に並べて返します。
        /// 毎フレーム読むので、読み出しはコンパイルした式にします (箱詰めの割り当てをしません)。
        /// </summary>
        public static Counter[] RendererCounters()
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (PropertyInfo p in typeof(ShadowRenderer).GetProperties(AnyInstance))
                if (p.Name.StartsWith("Last", StringComparison.Ordinal) && p.GetIndexParameters().Length == 0 && IsNumber(p.PropertyType)) names.Add(p.Name);
            foreach (FieldInfo f in typeof(ShadowRenderer).GetFields(AnyInstance))
                if (f.Name.StartsWith("Last", StringComparison.Ordinal) && IsNumber(f.FieldType)) names.Add(f.Name);
            foreach (string name in ExtraCounterNames) names.Add(name);
            var result = new List<Counter>();
            foreach (string name in names) result.Add(Counter(name));
            return result.ToArray();
        }

        /// <summary>ShadowRenderer の数を名前 (点でたどる道) で読む物を作ります。無い名前なら、いつも NaN を返します。</summary>
        public static Counter Counter(string path)
        {
            ParameterExpression renderer = Expression.Parameter(typeof(ShadowRenderer), "renderer");
            Expression body = renderer;
            foreach (string part in path.Split('.'))
            {
                MemberInfo member = FindMember(body.Type, part, null);
                if (member is null) return new Counter(path, null);
                body = Expression.MakeMemberAccess(body, member);
            }
            if (!IsNumber(body.Type)) return new Counter(path, null);
            Expression value = body.Type == typeof(bool)
                ? (Expression)Expression.Condition(body, Expression.Constant(1.0), Expression.Constant(0.0))
                : Expression.Convert(body, typeof(double));
            return new Counter(path, Expression.Lambda<Func<ShadowRenderer, double>>(value, renderer).Compile());
        }

        /// <summary>ShadowRenderer の int 配列 (CascadeRefreshState など) を名前で読む物を作ります。無い名前なら null を返す物にします。</summary>
        public static Func<ShadowRenderer, int[]> IntArray(string name)
        {
            MemberInfo member = FindMember(typeof(ShadowRenderer), name, typeof(int[]));
            if (member is null)
            {
                Note("ShadowRenderer." + name + " が見つかりません。");
                return r => null;
            }
            return Getter<ShadowRenderer, int[]>(member);
        }

        /// <summary>
        /// SunProbe の読み戻しの印 (イベントのクエリ) を、出したまままだ読んでいないときだけ返す物を作ります。4a8441b では
        /// ShadowRenderer.Probe (SunProbe) の PollIssued と PollQuery です。どちらかが無い版では、いつも null を返す物にします。
        /// </summary>
        public static Func<ShadowRenderer, Query> PendingProbeQuery()
        {
            MemberInfo probe = FindMember(typeof(ShadowRenderer), "Probe", null);
            MemberInfo issued = probe is null ? null : FindMember(MemberType(probe), "PollIssued", typeof(bool));
            MemberInfo query = probe is null ? null : FindMember(MemberType(probe), "PollQuery", typeof(Query));
            if (issued is null || query is null)
            {
                Note("SunProbe の PollIssued・PollQuery が見つからないので、読み戻しの印を待ちません (Driver.WaitForProbe)。");
                return r => null;
            }
            ParameterExpression renderer = Expression.Parameter(typeof(ShadowRenderer), "renderer");
            Expression owner = Expression.MakeMemberAccess(renderer, probe);
            Expression body = Expression.Condition(Expression.MakeMemberAccess(owner, issued), Expression.MakeMemberAccess(owner, query), Expression.Constant(null, typeof(Query)));
            return Expression.Lambda<Func<ShadowRenderer, Query>>(body, renderer).Compile();
        }

        // ---- 原点の移し替えと、1 フレームの長さ ----

        private static readonly MethodInfo ReoriginMethod = typeof(FrameRecorder).GetMethod("Reorigin", AnyInstance, null, new[] { typeof(NVector3) }, null);

        /// <summary>
        /// 地面に固定した座標系の原点を shift だけ移したことを、FrameRecorder.Reorigin で知らせます (移す前の座標 = 移したあとの座標 + shift)。
        /// Reorigin が無い版 (4a8441b から 113c76d まで) では偽を返します。そのときは呼ぶ側が、その版の TrackAnchor と同じく AnchorEpoch を進めます。
        /// </summary>
        public static bool Reorigin(FrameRecorder recorder, NVector3 shift)
        {
            if (ReoriginMethod is null)
            {
                Note("FrameRecorder.Reorigin が見つからないので、原点の移し替えは AnchorEpoch を進めて知らせます (その版の TrackAnchor と同じです)。");
                return false;
            }
            ReoriginMethod.Invoke(recorder, new object[] { shift });
            return true;
        }

        /// <summary>
        /// ShadowRenderer.FixedFrameSeconds があれば、1 フレームを seconds 秒として描かせます (時間で寄せる値が、測るたびに変わらないように)。
        /// 無い版では何もしません (その版はフレームごとに決まった割合で寄せるので、もともと測るたびに同じです)。
        /// </summary>
        public static void FixFrameSeconds(ShadowRenderer renderer, float seconds)
        {
            if (FixedFrameSeconds is null || !FixedFrameSeconds.CanWrite) return;
            FixedFrameSeconds.SetValue(renderer, seconds);
        }

        private static readonly PropertyInfo FixedFrameSeconds = typeof(ShadowRenderer).GetProperty("FixedFrameSeconds", AnyInstance);

        /// <summary>
        /// ShadowRenderer.BlockingProbeRead があれば、日の差さない場所の判定の読み戻しを、GPU を待って次のフレームで必ず読ませます。
        /// 見た目と走行中の変化の画像が、測るたびに同じになるようにするためです (待たない読み戻しは、届くフレームが GPU の進み具合で変わります)。
        /// 無い版では何もしません。時間の計測では使いません (BVE での動きと変わるため)。
        /// </summary>
        public static void SetBlockingProbeRead(ShadowRenderer renderer, bool on)
        {
            if (BlockingProbeRead is null || !BlockingProbeRead.CanWrite) return;
            BlockingProbeRead.SetValue(renderer, on);
        }

        private static readonly PropertyInfo BlockingProbeRead = typeof(ShadowRenderer).GetProperty("BlockingProbeRead", AnyInstance);

        // ---- 場面の時刻と、運転中の切り替え ----

        private static readonly PropertyInfo SceneTimeHoursProperty = typeof(ShadowRenderer).GetProperty("SceneTimeHours", AnyInstance);

        /// <summary>
        /// --time: 場面の時刻 [時] を ShadowRenderer.SceneTimeHours に書きます (本体では BVE の時刻から毎フレーム書く値です)。
        /// 無い版では何もせず、そのことを Notes に書きます。
        /// </summary>
        public static void SetSceneTime(ShadowRenderer renderer, double hours)
        {
            if (SceneTimeHoursProperty is null || !SceneTimeHoursProperty.CanWrite || SceneTimeHoursProperty.PropertyType != typeof(double))
            {
                Note("ShadowRenderer.SceneTimeHours が見つからないので、--time は使いません。");
                return;
            }
            SceneTimeHoursProperty.SetValue(renderer, hours);
        }

        private static readonly PropertyInfo SunTowardCameraProperty = typeof(ShadowRenderer).GetProperty("SunTowardCamera", AnyInstance);
        private static readonly PropertyInfo DayCycleActiveProperty = typeof(ShadowRenderer).GetProperty("DayCycleActive", AnyInstance);
        private static readonly PropertyInfo UndergroundFactorProperty = typeof(ShadowRenderer).GetProperty("UndergroundFactor", AnyInstance);

        /// <summary>
        /// --follow-sun: 本体 (ShadowExtension.Light の UseSunDirection) が光源 0 に書く太陽の向き (カメラの座標で、光源へ向かう向き) です。
        /// 時刻による変化が働いていて、地下の度合いが半分より小さいときだけ返します。それ以外と、その仕組みの無い版では null です。
        /// </summary>
        public static NVector3? SunTowardCamera(ShadowRenderer renderer)
        {
            if (SunTowardCameraProperty is null || DayCycleActiveProperty is null || UndergroundFactorProperty is null
                || SunTowardCameraProperty.PropertyType != typeof(NVector3?))
            {
                Note("ShadowRenderer.SunTowardCamera か DayCycleActive か UndergroundFactor が見つからないので、--follow-sun は使いません。");
                return null;
            }
            if (!(bool)DayCycleActiveProperty.GetValue(renderer)) return null;
            if (!(1 - Convert.ToSingle(UndergroundFactorProperty.GetValue(renderer)) > 0.5f)) return null;
            var sun = (NVector3?)SunTowardCameraProperty.GetValue(renderer);
            return sun.HasValue && sun.Value.LengthSquared() > 1e-8f ? sun : null;
        }

        private static readonly MethodInfo CopyFromMethod = typeof(ShadowSettings).GetMethod("CopyFrom", AnyInstance, null, new[] { typeof(ShadowSettings) }, null);
        private static readonly MethodInfo RedrawShadowMapsMethod = typeof(ShadowRenderer).GetMethod("RedrawShadowMaps", AnyInstance, null, Type.EmptyTypes, null);
        private static readonly MethodInfo InvalidateCascadeCacheMethod = typeof(ShadowRenderer).GetMethod("InvalidateCascadeCache", AnyInstance, null, Type.EmptyTypes, null);
        private static readonly MethodInfo TouchesShadowMapsMethod = FindTouchesShadowMaps();

        private static MethodInfo FindTouchesShadowMaps()
        {
            Type catalog = typeof(ShadowSettings).Assembly.GetType("BveShadow.Core.RuntimeItemCatalog");
            return catalog?.GetMethod("TouchesShadowMaps", AnyStatic, null, new[] { typeof(IEnumerable<string>) }, null);
        }

        /// <summary>
        /// --switch: 運転中の切り替え (RuntimeControls.ApplyRuntimeChanges) と同じく、組み直した設定 changed を、描画の部品が持つ設定 target へ
        /// CopyFrom で写し、変えたキーが影マップに関わるときだけ ShadowRenderer.RedrawShadowMaps を呼びます。
        /// 光の向きが跳ぶキー (RuntimeItemCatalog.TouchesLightDirection) では ShadowRenderer.DropFarShadows も呼びます ("far"、"redraw+far")。
        /// 何をしたかを返します: "redraw" (描き直し)、"none" (描き直さない)、"invalidate" (選んで描き直す仕組みの無い版。その版の
        /// ApplyRuntimeChanges と同じく、いつも InvalidateCascadeCache)、"skip" (CopyFrom の無い版。何もしません)。
        /// </summary>
        public static string ApplyRuntimeChange(ShadowRenderer renderer, ShadowSettings target, ShadowSettings changed, IEnumerable<string> keys)
        {
            if (CopyFromMethod is null)
            {
                Note("ShadowSettings.CopyFrom が見つからないので、--switch は使いません。");
                return "skip";
            }
            CopyFromMethod.Invoke(target, new object[] { changed });
            if (TouchesShadowMapsMethod is null || RedrawShadowMapsMethod is null)
            {
                Note("RuntimeItemCatalog.TouchesShadowMaps か ShadowRenderer.RedrawShadowMaps が見つからないので、--switch のたびに InvalidateCascadeCache を呼びます (その版の運転中の切り替えと同じです)。");
                if (InvalidateCascadeCacheMethod is null)
                {
                    Note("ShadowRenderer.InvalidateCascadeCache も見つかりません。--switch では影マップを捨てません。");
                    return "none";
                }
                InvalidateCascadeCacheMethod.Invoke(renderer, null);
                return "invalidate";
            }
            // 光の向きが跳ぶキー (季節など) では、遠景の影マップを捨てます (その仕組みのある版だけ)。
            bool far = TouchesLightDirectionMethod != null && DropFarShadowsMethod != null && (bool)TouchesLightDirectionMethod.Invoke(null, new object[] { keys });
            bool redraw = (bool)TouchesShadowMapsMethod.Invoke(null, new object[] { keys });
            if (redraw) RedrawShadowMapsMethod.Invoke(renderer, null);
            if (far) DropFarShadowsMethod.Invoke(renderer, null);
            return redraw ? (far ? "redraw+far" : "redraw") : (far ? "far" : "none");
        }

        private static readonly MethodInfo DropFarShadowsMethod = typeof(ShadowRenderer).GetMethod("DropFarShadows", AnyInstance, null, Type.EmptyTypes, null);
        private static readonly MethodInfo TouchesLightDirectionMethod = typeof(ShadowSettings).Assembly.GetType("BveShadow.Core.RuntimeItemCatalog")
            ?.GetMethod("TouchesLightDirection", AnyStatic, null, new[] { typeof(IEnumerable<string>) }, null);

        // ---- 距離程に沿って変わる真北の向き (--north-drift) ----

        private static ShadowRenderer DriftRenderer;
        private static Action<ShadowRenderer, double> DriftLocation;
        private static bool DriftMissing;

        /// <summary>
        /// --north-drift: 真北の向きが距離程 10 km あたり degreesPer10Km [度] ずつ変わる場所の値 (SunSite) を作って ShadowRenderer.SunSite に入れ、
        /// 自列車の距離程 location を毎フレーム ShadowRenderer.SunLocation に書きます。地面に固定した座標系の向き (FrameRecorder.AnchorHeading) は 0 度にします。
        /// 場所 (緯度と経度、標準時) と始まりの北は、その ShadowRenderer の設定 (BveShadow.ini) の値です。
        /// その仕組みの無い版では何もせず、そのことを Notes に書きます。毎フレームの書き込みは、コンパイルした式でします (割り当てません)。
        /// </summary>
        public static void NorthDrift(ShadowRenderer renderer, FrameRecorder recorder, double location, double degreesPer10Km)
        {
            if (DriftMissing) return;
            if (!ReferenceEquals(renderer, DriftRenderer))
            {
                try
                {
                    Assembly core = typeof(ShadowSettings).Assembly;
                    Type siteType = core.GetType("BveShadow.Core.Sun.SunSite");
                    Type resolver = core.GetType("BveShadow.Core.Sun.SunResolver");
                    Type iniType = core.GetType("BveShadow.Core.Sun.SunIniValues");
                    Type trackType = core.GetType("BveShadow.Core.Sun.TrackGeometry");
                    Type methodType = core.GetType("BveShadow.Core.Sun.SunNorthMethod");
                    PropertyInfo siteProperty = typeof(ShadowRenderer).GetProperty("SunSite", AnyInstance);
                    PropertyInfo locationProperty = typeof(ShadowRenderer).GetProperty("SunLocation", AnyInstance);
                    PropertyInfo anchorHeading = typeof(FrameRecorder).GetProperty("AnchorHeading", AnyInstance);
                    FieldInfo settingsField = typeof(ShadowRenderer).GetField("Settings", AnyInstance);
                    if (siteType is null || resolver is null || iniType is null || trackType is null || methodType is null
                        || siteProperty is null || locationProperty is null || anchorHeading is null || settingsField is null)
                    {
                        DriftMissing = true;
                        Note("ShadowRenderer.SunSite (路線の初めの直線から測る太陽の向き) が見つからないので、--north-drift は使いません。");
                        return;
                    }

                    var settings = (ShadowSettings)settingsField.GetValue(renderer);
                    double north = SettingNumber(settings, "SunNorth", 0), latitude = SettingNumber(settings, "SunLatitude", 35.7);
                    double longitude = SettingNumber(settings, "SunLongitude", 139.7), meridian = SettingNumber(settings, "TimeZoneMeridian", 135);
                    object ini = Activator.CreateInstance(iniType, north, latitude, longitude, meridian);
                    object track = trackType.GetMethod("Build", AnyStatic).Invoke(null, new object[] { new double[0], new double[0] });
                    object site = resolver.GetMethod("Resolve", AnyStatic).Invoke(null, new[] { null, track, null, null, ini, null });
                    // 距離程 0 m から 1000 km まで、まっすぐに変わる折れ線です。
                    const double length = 1000000;
                    siteType.GetMethod("SetProfileNorth", AnyInstance).Invoke(site, new object[]
                    {
                        Enum.Parse(methodType, "Points"), north, new[] { 0.0, length }, new[] { north, north + degreesPer10Km * (length / 10000) },
                    });
                    siteProperty.SetValue(renderer, site);
                    anchorHeading.SetValue(recorder, 0.0);
                    if (DriftLocation is null) DriftLocation = Setter<ShadowRenderer, double>(locationProperty);
                    DriftRenderer = renderer;
                }
                catch (Exception ex)
                {
                    DriftMissing = true;
                    Note("--north-drift の用意に失敗したので、使いません: " + (ex.InnerException ?? ex).Message);
                    return;
                }
            }
            DriftLocation(renderer, location);
        }

        private static double SettingNumber(ShadowSettings settings, string name, double fallback)
        {
            PropertyInfo property = typeof(ShadowSettings).GetProperty(name, AnyInstance);
            return property is null ? fallback : Convert.ToDouble(property.GetValue(settings));
        }

        private static Type MemberType(MemberInfo member) => member is PropertyInfo p ? p.PropertyType : ((FieldInfo)member).FieldType;

        private static bool IsNumber(Type t)
            => t == typeof(int) || t == typeof(long) || t == typeof(float) || t == typeof(double) || t == typeof(bool);

        /// <summary>名前の同じフィールドかプロパティを探します。type が null でなければ、その型の物だけにします。</summary>
        private static MemberInfo FindMember(Type owner, string name, Type type)
        {
            PropertyInfo property = owner.GetProperty(name, AnyInstance);
            if (property != null && property.GetIndexParameters().Length == 0 && property.GetGetMethod(true) != null && (type is null || property.PropertyType == type)) return property;
            FieldInfo field = owner.GetField(name, AnyInstance);
            if (field != null && (type is null || field.FieldType == type)) return field;
            return null;
        }

        private static Func<TOwner, TValue> Getter<TOwner, TValue>(MemberInfo member)
        {
            ParameterExpression owner = Expression.Parameter(typeof(TOwner), "owner");
            Expression body = Expression.MakeMemberAccess(owner, member);
            if (body.Type != typeof(TValue)) body = Expression.Convert(body, typeof(TValue));
            return Expression.Lambda<Func<TOwner, TValue>>(body, owner).Compile();
        }

        private static Action<TOwner, TValue> Setter<TOwner, TValue>(MemberInfo member)
        {
            // readonly のフィールドは式では書けないので、遅くてもリフレクションで書きます (配列を広げるときだけ使います)。
            if (member is FieldInfo f && f.IsInitOnly) return (o, v) => f.SetValue(o, v);
            ParameterExpression owner = Expression.Parameter(typeof(TOwner), "owner");
            ParameterExpression value = Expression.Parameter(typeof(TValue), "value");
            return Expression.Lambda<Action<TOwner, TValue>>(Expression.Assign(Expression.MakeMemberAccess(owner, member), value), owner, value).Compile();
        }
    }

    /// <summary>ShadowRenderer の数を 1 つ読む物です。版に無い数は NaN を返します。</summary>
    internal sealed class Counter
    {
        public readonly string Name;
        private readonly Func<ShadowRenderer, double> Reader;

        public Counter(string name, Func<ShadowRenderer, double> reader)
        {
            Name = name;
            Reader = reader;
        }

        /// <summary>この版に、この数があるかどうかです。</summary>
        public bool Exists => Reader != null;

        public double Read(ShadowRenderer renderer) => Reader is null ? double.NaN : Reader(renderer);
    }

    /// <summary>
    /// FrameRecorder の記録へ、FrameRecorder.OnModelDraw の代わりに 1 件ずつ足します。
    /// 配列と件数で持つ版では、フレームの初め (<see cref="BeginFrame"/>) に入れ物と件数を 1 回だけ読み、終わり (<see cref="EndFrame"/>) に件数を 1 回だけ書きます。
    /// 1 件ごとに読み書きの口 (デリゲート) を 3 回呼ぶと、本体の FrameRecorder が配列へ 1 件足す (List.Add と同じくらいの) 手間より重くなり、
    /// 測定道具の手間だけで B の「記録」が 0.02〜0.05 ms 長く出たためです (段階 3)。List で持つ版は今までどおり List.Add です。
    /// </summary>
    internal sealed class RecordSink
    {
        private readonly List<DrawRecord> List;
        private readonly FrameRecorder Owner;
        private readonly Func<FrameRecorder, DrawRecord[]> GetArray;
        private readonly Action<FrameRecorder, DrawRecord[]> SetArray;
        private readonly Func<FrameRecorder, int> GetCount;
        private readonly Action<FrameRecorder, int> SetCount;

        /// <summary>配列と件数で持つ版の、このフレームの入れ物と件数です (BeginFrame で読み、EndFrame で件数を書き戻します)。</summary>
        private DrawRecord[] Frame;
        private int FrameCount;

        public RecordSink(List<DrawRecord> list) => List = list;

        public RecordSink(FrameRecorder owner, Func<FrameRecorder, DrawRecord[]> getArray, Action<FrameRecorder, DrawRecord[]> setArray,
            Func<FrameRecorder, int> getCount, Action<FrameRecorder, int> setCount)
        {
            Owner = owner;
            GetArray = getArray;
            SetArray = setArray;
            GetCount = getCount;
            SetCount = setCount;
        }

        /// <summary>FrameRecorder.BeginFrame のあとに呼びます。</summary>
        public void BeginFrame()
        {
            if (List != null) return;
            Frame = GetArray(Owner);
            FrameCount = GetCount(Owner);
        }

        /// <summary>FrameRecorder.EndFrame の前に呼びます。足した件数を FrameRecorder に書き戻します。</summary>
        public void EndFrame()
        {
            if (List != null) return;
            SetCount(Owner, FrameCount);
        }

        public void Add(ref DrawRecord record)
        {
            if (List != null)
            {
                List.Add(record);
                return;
            }
            if (Frame is null || FrameCount >= Frame.Length)
            {
                var grown = new DrawRecord[Math.Max(4096, (Frame?.Length ?? 0) * 2)];
                if (Frame != null) Array.Copy(Frame, grown, FrameCount);
                SetArray(Owner, grown);
                Frame = grown;
            }
            Frame[FrameCount++] = record;
        }
    }
}
