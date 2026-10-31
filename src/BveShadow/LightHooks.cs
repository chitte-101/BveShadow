using System;
using System.Reflection;

using HarmonyLib;
using SlimDX;
using SlimDX.Direct3D9;

namespace BveShadow
{
    /// <summary>
    /// BVE がブロック (25 m) ごとに路線の光を装置に設定する処理 (MapLight.Apply) と、ブロックを描く処理 (StructureBlock.Draw) への割り込みです。
    /// 1 フレームに 60 回ほど (不透明な面と半透明の面で 2 回ずつ) 呼ばれるので、FastDrawHooks と同じく Harmony の静的メソッドで直接受け、
    /// 引数の配列やイベントを作りません (路線の指定で、ブロックごとに光を変えるため。仕様 6.7 の 12〜16)。
    /// </summary>
    internal static class LightHooks
    {
        private const string HarmonyId = "BveShadow.Light";

        private static ShadowExtension Owner;
        private static Harmony Instance;

        /// <summary>MapLight.Apply の後ろに割り込みます。入れられなければ偽を返し、呼び出し元は BveEx の割り込みを使います。</summary>
        public static bool TryInstallApply(ShadowExtension owner, MethodBase apply, out string error)
        {
            error = null;
            try
            {
                Harmony harmony = Instance ?? new Harmony(HarmonyId);
                harmony.Patch(apply, postfix: new HarmonyMethod(typeof(LightHooks), nameof(ApplyPostfix)));
                Owner = owner;
                Instance = harmony;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// StructureBlock.Draw の前後に割り込み、いま描いているブロックを知らせます。BveShadow がブロックを描かせない描き方
        /// (TransparentOrder = bve、またはブロックの描画メソッドを見つけられなかったとき) で、光をそのブロックの距離程で求めるために使います。
        /// </summary>
        public static bool TryInstallBlockDraw(ShadowExtension owner, MethodBase blockDraw, out string error)
        {
            error = null;
            try
            {
                Harmony harmony = Instance ?? new Harmony(HarmonyId);
                harmony.Patch(blockDraw,
                    prefix: new HarmonyMethod(typeof(LightHooks), nameof(BlockDrawPrefix)),
                    postfix: new HarmonyMethod(typeof(LightHooks), nameof(BlockDrawPostfix)));
                Owner = owner;
                Instance = harmony;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// BVE のクラスのプロパティを、確保せずに読む口を作ります (BveTypes の口は値を object で返すので、読むたびに箱を作るため)。
        /// getter は BVE 側のプロパティの get メソッドです。作れなければ null を返し、呼び出し元は BveTypes の口を使います。
        /// </summary>
        public static Func<object, T> CreateGetter<T>(MethodInfo getter)
        {
            try
            {
                if (getter is null || getter.IsStatic || getter.ReturnType != typeof(T) || getter.GetParameters().Length != 0) return null;
                Type owner = getter.DeclaringType;
                if (owner is null || owner.IsValueType) return null;
                var method = new System.Reflection.Emit.DynamicMethod("BveShadow_Get_" + getter.Name, typeof(T), new[] { typeof(object) }, owner.Module, true);
                System.Reflection.Emit.ILGenerator il = method.GetILGenerator();
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                il.Emit(System.Reflection.Emit.OpCodes.Castclass, owner);
                il.Emit(getter.IsVirtual ? System.Reflection.Emit.OpCodes.Callvirt : System.Reflection.Emit.OpCodes.Call, getter);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                return (Func<object, T>)method.CreateDelegate(typeof(Func<object, T>));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Uninstall()
        {
            try { Instance?.UnpatchAll(HarmonyId); }
            catch (Exception) { }
            Instance = null;
            Owner = null;
        }

        // 引数は位置で受けます (__0 は装置、__1 はブロックからカメラへの行列)。
        private static void ApplyPostfix(object __instance, Device __0, Matrix __1) => Owner?.OnBlockLightApplied(__instance, __0, true, __1);

        private static void BlockDrawPrefix(object __instance) => Owner?.OnBlockDrawing(__instance);

        private static void BlockDrawPostfix() => Owner?.OnBlockDrawn();
    }
}
