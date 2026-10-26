using System;
using System.Collections.Generic;

using SlimDX;
using SlimDX.Direct3D9;

using NMatrix = System.Numerics.Matrix4x4;

namespace BveShadow.Rendering
{
    internal struct DrawRecord
    {
        public ModelInfo Model;

        /// <summary>モデル座標からカメラ空間への変換 (D3D の World × View) です。</summary>
        public NMatrix ModelToCamera;

        public Cull CullMode;

        /// <summary>BVE がこのモデルを描いたときに固定機能ライティングが有効だったかどうかです。</summary>
        public bool Lighting;

        /// <summary>BVE がこのモデルを描いたときの深度の扱いです。背景として描かれたものを見分けるために記録します。</summary>
        public int ZEnable;
        public bool ZWrite;
        public int ZFunc;

        /// <summary>BVE がこのモデルに使ったアルファテストの基準値 (0〜1) です。0 ならアルファテストなしです。</summary>
        public float AlphaRef;

        /// <summary>BVE がこのモデルをアルファ合成で描いたかどうかです。</summary>
        public bool AlphaBlend;

        /// <summary>BVE が深度を書かずに描いた (半透明パスの) モデルかどうかです。影は落としませんが、影は受けます。</summary>
        public bool TransparentPass;
    }

    /// <summary>
    /// ObjectDrawer.Draw の間に BVE が描いた不透明パスのモデルを記録します。
    /// 記録したものを、描画の最後に影マップと影の重ね描きでもう一度描きます。
    /// </summary>
    internal sealed class FrameRecorder
    {
        private readonly ModelInfoCache Cache;
        private readonly List<DrawRecord> Records = new List<DrawRecord>(4096);

        private int SuppressDepth;

        public FrameRecorder(ModelInfoCache cache)
        {
            Cache = cache;
        }

        public bool IsRecording { get; private set; }
        public IReadOnlyList<DrawRecord> Draws => Records;

        /// <summary>このフレームで呼ばれた Model.Draw の内訳です。調査用です。</summary>
        public int TotalCalls { get; private set; }
        public int TransparentPassCalls { get; private set; }
        public int SuppressedCalls { get; private set; }
        public int UnsupportedModelCalls { get; private set; }

        /// <summary>StructureDrawer.Draw に渡されたビュー行列です。ブロック座標系からカメラへの変換です。</summary>
        public NMatrix? StructureView { get; private set; }

        public void BeginFrame()
        {
            Records.Clear();
            StructureView = null;
            SuppressDepth = 0;
            TotalCalls = 0;
            TransparentPassCalls = 0;
            SuppressedCalls = 0;
            UnsupportedModelCalls = 0;
            IsRecording = true;
        }

        public void EndFrame() => IsRecording = false;

        /// <summary>背景 (空) の描画中は記録しません。</summary>
        public void PushSuppress() => SuppressDepth++;

        public void PopSuppress() => SuppressDepth = Math.Max(0, SuppressDepth - 1);

        public void SetStructureView(Matrix view)
        {
            if (IsRecording && StructureView is null) StructureView = MatrixConvert.ToNumerics(view);
        }

        public void OnModelDraw(object modelSource, Device device, bool skipZWrite)
        {
            if (!IsRecording || modelSource is null) return;

            TotalCalls++;
            if (SuppressDepth > 0)
            {
                SuppressedCalls++;
                return;
            }
            if (skipZWrite) TransparentPassCalls++;

            ModelInfo info = Cache.Get(modelSource);
            if (info is null)
            {
                UnsupportedModelCalls++;
                return;
            }

            Matrix world = device.GetTransform(TransformState.World);
            Matrix view = device.GetTransform(TransformState.View);

            Records.Add(new DrawRecord
            {
                Model = info,
                ModelToCamera = MatrixConvert.ToNumerics(world * view),
                CullMode = (Cull)device.GetRenderState(RenderState.CullMode),
                Lighting = device.GetRenderState(RenderState.Lighting) != 0,
                TransparentPass = skipZWrite,
                ZEnable = device.GetRenderState(RenderState.ZEnable),
                ZWrite = device.GetRenderState(RenderState.ZWriteEnable) != 0,
                ZFunc = device.GetRenderState(RenderState.ZFunc),
                AlphaRef = device.GetRenderState(RenderState.AlphaTestEnable) != 0
                    ? Math.Max(1, device.GetRenderState(RenderState.AlphaRef) & 0xFF) / 255f
                    : 0f,
                AlphaBlend = device.GetRenderState(RenderState.AlphaBlendEnable) != 0,
            });
        }
    }

    internal static class MatrixConvert
    {
        public static NMatrix ToNumerics(Matrix m) => new NMatrix(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);

        public static Matrix ToSlimDX(NMatrix m) => new Matrix
        {
            M11 = m.M11, M12 = m.M12, M13 = m.M13, M14 = m.M14,
            M21 = m.M21, M22 = m.M22, M23 = m.M23, M24 = m.M24,
            M31 = m.M31, M32 = m.M32, M33 = m.M33, M34 = m.M34,
            M41 = m.M41, M42 = m.M42, M43 = m.M43, M44 = m.M44,
        };
    }
}
