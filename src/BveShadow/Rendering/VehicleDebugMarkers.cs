using System;
using System.Runtime.InteropServices;

using SlimDX;
using SlimDX.Direct3D9;

using BveShadow.Core;
using BveShadow.Core.Vehicles;

using NVector2 = System.Numerics.Vector2;

namespace BveShadow.Rendering
{
    /// <summary>
    /// VehicleDebug の灯の目印です (車両の仕様 12.2)。灯の位置の十字と光軸の線、前の端の面の枠と車体の中心線を、画面のいちばん上に線で描きます。
    /// 運転士の目から前の端と中心線までの置き方 ([ViewPoint] の符号。未確認 U1) を、直線の区間で確かめるのに使います。
    /// 線分は Core の VehicleMarkerGeometry で求め、頂点の配列は 1 回だけ確保します。描くのは VehicleDebug = true のときだけです。
    /// </summary>
    internal sealed partial class ShadowRenderer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MarkerVertex
        {
            public Vector4 Position;
            public int Color;
        }

        private readonly MarkerSegment[] MarkerSegments = new MarkerSegment[VehicleMarkerGeometry.MaxSegments];
        private readonly MarkerVertex[] MarkerVertices = new MarkerVertex[VehicleMarkerGeometry.MaxSegments * 2];

        /// <summary>
        /// 目印を描く灯 (車両の灯火の計画の Lamps) です。VehicleDebug の車両で ShadowExtension がシナリオを開いたときに渡し、閉じたら null にします。
        /// null なら何も描きません。
        /// </summary>
        public LampPlan[] VehicleMarkerLamps { get; set; }

        /// <summary>灯の目印を描きます。BVE の景色と BveShadow の光を描き終えたあとに呼びます。深度は見ません (いちばん上に描きます)。</summary>
        private void RenderVehicleMarkers(Device device, SceneState scene, Viewport viewport)
        {
            LampPlan[] lamps = VehicleMarkerLamps;
            if (lamps is null) return;

            // 灯と同じ置き方 (LocalLights.RenderLocalLights) で、車両の座標をカメラの座標へ直します。
            VehicleLightOutput vehicle = Vehicle.Active ? Vehicle : VehicleLightOutput.FromSettings(Settings, HighBeam);
            VehicleOrigin origin = Vehicle.Active ? CurrentTrainOrigin : VehicleOrigin.FromSettings(Settings);
            VehicleSpace space = VehicleSpace.Create(scene.HasStableSpace, scene.BlockFromCamera, scene.Projection.Forward, in origin);
            int count = VehicleMarkerGeometry.Build(lamps, vehicle.LitMask, Vehicle.Active, in space, vehicle.BeamDrop, origin.BoxWidth, origin.BoxHeight, MarkerSegments);

            int vertices = 0;
            for (int i = 0; i < count; i++)
            {
                if (!VehicleMarkerGeometry.Project(in MarkerSegments[i], scene.ProjectionMatrix, scene.Projection.Forward, scene.Projection.Near,
                    viewport.X, viewport.Y, viewport.Width, viewport.Height, out NVector2 a, out NVector2 b)) continue;
                int color = unchecked((int)MarkerSegments[i].Color);
                MarkerVertices[vertices++] = new MarkerVertex { Position = new Vector4(a.X - 0.5f, a.Y - 0.5f, 0, 1), Color = color };
                MarkerVertices[vertices++] = new MarkerVertex { Position = new Vector4(b.X - 0.5f, b.Y - 0.5f, 0, 1), Color = color };
            }
            if (vertices == 0) return;

            SetCommonStates(device, 0);
            device.SetRenderState(RenderState.ZWriteEnable, false);
            device.SetRenderState(RenderState.AlphaBlendEnable, false);
            device.SetRenderState(RenderState.CullMode, Cull.None);
            device.SetRenderState(RenderState.DepthBias, 0f);
            device.SetRenderState(RenderState.SlopeScaleDepthBias, 0f);
            device.SetRenderState(RenderState.ColorWriteEnable, ColorWriteEnable.Red | ColorWriteEnable.Green | ColorWriteEnable.Blue);
            device.SetTexture(0, null);
            // シェーダーを使わず、頂点の色をそのまま出します (描き終えたら、ステートブロックが元に戻します)。
            device.SetTextureStageState(0, TextureStage.ColorOperation, TextureOperation.SelectArg1);
            device.SetTextureStageState(0, TextureStage.ColorArg1, TextureArgument.Diffuse);
            device.SetTextureStageState(0, TextureStage.AlphaOperation, TextureOperation.SelectArg1);
            device.SetTextureStageState(0, TextureStage.AlphaArg1, TextureArgument.Diffuse);
            device.SetTextureStageState(1, TextureStage.ColorOperation, TextureOperation.Disable);
            device.SetTextureStageState(1, TextureStage.AlphaOperation, TextureOperation.Disable);
            device.VertexShader = null;
            device.PixelShader = null;
            device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Diffuse;
            device.DrawUserPrimitives(PrimitiveType.LineList, vertices / 2, MarkerVertices);
        }
    }
}
