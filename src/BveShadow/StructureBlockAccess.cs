using System;
using System.Reflection;
using System.Reflection.Emit;

using SlimDX;

using BveTypes.ClassWrappers;
using TypeWrapping;

namespace BveShadow
{
    /// <summary>
    /// ストラクチャーのブロック (StructureDrawer の Blocks・描く範囲と、StructureBlock の WorldMatrix・Draw) を、BveTypes の包みを作らずに読み、呼ぶ口です。
    /// BveTypes の口は、ブロックを 1 つ読むたびに包みを作り、行列や番号を object の箱に入れて返し、描画は MethodInfo.Invoke で呼びます。
    /// 1 フレームに 50〜100 ブロックを 2〜3 回たどる (基準の付け替えを追う、不透明な面と半透明な面を描かせる) ので、IL で直に読む口を作ります。
    /// </summary>
    internal sealed class StructureBlockAccess
    {
        private StructureBlockAccess()
        {
        }

        /// <summary>StructureDrawer の実体から、ブロックの実体の配列を返します (配列の共変で object[] として受けます)。</summary>
        public Func<object, object[]> Blocks { get; private set; }

        /// <summary>StructureDrawer の実体の、描く範囲の最初のブロックの番号です。</summary>
        public Func<object, int> MinDrawBlockIndex { get; private set; }

        /// <summary>StructureDrawer の実体の、描く範囲の最後のブロックの番号 + 1 です。</summary>
        public Func<object, int> MaxDrawBlockIndexPlus1 { get; private set; }

        /// <summary>ブロックの実体の、ブロックの座標系から BVE の描画の基準の座標系への行列です。</summary>
        public Func<object, Matrix> WorldMatrix { get; private set; }

        /// <summary>BVE の型の情報 (StructureDrawer と StructureBlock) から口を作ります。作れなければ null を返し、理由を error に入れます。</summary>
        public static StructureBlockAccess TryCreate(ClassMemberSet drawer, ClassMemberSet block, out string error)
        {
            error = null;
            try
            {
                var access = new StructureBlockAccess
                {
                    Blocks = CreateArrayGetter(drawer.GetSourcePropertyGetterOf(nameof(StructureDrawer.Blocks)).Source),
                    MinDrawBlockIndex = CreateFieldGetter<int>(drawer.GetSourceFieldOf(nameof(StructureDrawer.MinDrawBlockIndex)).Source),
                    MaxDrawBlockIndexPlus1 = CreateFieldGetter<int>(drawer.GetSourceFieldOf(nameof(StructureDrawer.MaxDrawBlockIndexPlus1)).Source),
                    WorldMatrix = LightHooks.CreateGetter<Matrix>(block.GetSourcePropertyGetterOf(nameof(StructureBlock.WorldMatrix)).Source),
                };
                if (access.Blocks is null || access.MinDrawBlockIndex is null || access.MaxDrawBlockIndexPlus1 is null || access.WorldMatrix is null)
                {
                    error = "読む口を作れない物がありました";
                    return null;
                }
                return access;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// ブロックを描くメソッド (block.Draw(provider, view, transparent)) を、引数の配列と箱を作らずに呼ぶ口を作ります。
        /// 引数の形が合わなければ null を返し、呼び出し元は MethodInfo.Invoke で呼びます。
        /// </summary>
        public static Action<object, object, Matrix, bool> CreateDraw(MethodInfo draw)
        {
            try
            {
                if (draw is null || draw.IsStatic || draw.ReturnType != typeof(void)) return null;
                ParameterInfo[] p = draw.GetParameters();
                if (p.Length != 3 || p[0].ParameterType.IsValueType || p[1].ParameterType != typeof(Matrix) || p[2].ParameterType != typeof(bool)) return null;
                Type owner = draw.DeclaringType;
                if (owner is null || owner.IsValueType) return null;
                var method = new DynamicMethod("BveShadow_DrawBlock", typeof(void), new[] { typeof(object), typeof(object), typeof(Matrix), typeof(bool) }, owner.Module, true);
                ILGenerator il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, owner);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, p[0].ParameterType);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(draw.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, draw);
                il.Emit(OpCodes.Ret);
                return (Action<object, object, Matrix, bool>)method.CreateDelegate(typeof(Action<object, object, Matrix, bool>));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>参照型の要素の配列を返すプロパティの get を、object[] で受ける口にします。</summary>
        private static Func<object, object[]> CreateArrayGetter(MethodInfo getter)
        {
            if (getter is null || getter.IsStatic || getter.GetParameters().Length != 0) return null;
            Type type = getter.ReturnType;
            if (!type.IsArray || type.GetArrayRank() != 1 || type.GetElementType().IsValueType) return null;
            Type owner = getter.DeclaringType;
            if (owner is null || owner.IsValueType) return null;
            var method = new DynamicMethod("BveShadow_Get_" + getter.Name, typeof(object[]), new[] { typeof(object) }, owner.Module, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
            il.Emit(OpCodes.Ret);
            return (Func<object, object[]>)method.CreateDelegate(typeof(Func<object, object[]>));
        }

        /// <summary>フィールドを、箱を作らずに読む口にします。</summary>
        private static Func<object, T> CreateFieldGetter<T>(FieldInfo field)
        {
            if (field is null || field.IsStatic || field.FieldType != typeof(T)) return null;
            Type owner = field.DeclaringType;
            if (owner is null || owner.IsValueType) return null;
            var method = new DynamicMethod("BveShadow_Field_" + field.Name, typeof(T), new[] { typeof(object) }, owner.Module, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<object, T>)method.CreateDelegate(typeof(Func<object, T>));
        }
    }
}
