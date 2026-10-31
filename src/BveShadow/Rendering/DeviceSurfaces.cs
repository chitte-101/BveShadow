using System;
using System.Runtime.InteropServices;
using System.Reflection;

using SlimDX;
using SlimDX.Direct3D9;

namespace BveShadow.Rendering
{
    /// <summary>D3D9 の面を取得し、SlimDX が既に持っているラッパーの所有権を保ちます。</summary>
    internal sealed class DeviceSurfaces
    {
        private const int NotFound = unchecked((int)0x88760866);
        private static readonly Func<IntPtr, ComObject> FindObject = CreateObjectLookup();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetRenderTargetDelegate(IntPtr device, int index, out IntPtr surface);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDepthStencilDelegate(IntPtr device, out IntPtr surface);

        private readonly IntPtr DevicePointer;
        private readonly GetRenderTargetDelegate GetRenderTarget;
        private readonly GetDepthStencilDelegate GetDepthStencil;

        public DeviceSurfaces(Device device)
        {
            DevicePointer = device.ComPointer;
            IntPtr vtable = Marshal.ReadIntPtr(DevicePointer);
            // IDirect3DDevice9 の公開 COM インターフェースのスロットです。
            GetRenderTarget = Marshal.GetDelegateForFunctionPointer<GetRenderTargetDelegate>(Marshal.ReadIntPtr(vtable, 38 * IntPtr.Size));
            GetDepthStencil = Marshal.GetDelegateForFunctionPointer<GetDepthStencilDelegate>(Marshal.ReadIntPtr(vtable, 40 * IntPtr.Size));
        }

        public SurfaceLease RenderTarget(int index)
        {
            int result = GetRenderTarget(DevicePointer, index, out IntPtr pointer);
            return Acquire(result, pointer);
        }

        public SurfaceLease DepthStencil()
        {
            int result = GetDepthStencil(DevicePointer, out IntPtr pointer);
            return Acquire(result, pointer);
        }

        private static SurfaceLease Acquire(int result, IntPtr pointer)
        {
            if (result == NotFound) return default;
            Marshal.ThrowExceptionForHR(result);
            if (pointer == IntPtr.Zero) return default;

            try
            {
                // SlimDX の GetRenderTarget は既存のラッパーを返し、取得時の AddRef を内部で相殺します。
                // その戻り値を Dispose すると BVE が持つ同じラッパーまで無効になるため、先に所有者を調べます。
                Surface existing = FindObject(pointer) as Surface;
                if (existing != null) return new SurfaceLease(existing, false);
                return new SurfaceLease(Surface.FromPointer(pointer), true);
            }
            finally
            {
                // 新しい FromPointer ラッパーは QueryInterface で自分の参照を取得します。
                Marshal.Release(pointer);
            }
        }

        private static Func<IntPtr, ComObject> CreateObjectLookup()
        {
            // SlimDX 4.0.13.44 の内部テーブル検索を、起動時に一度だけ結び付けます。
            // Objects プロパティによる全リソースのコピーを毎フレーム作ることを避けます。
            MethodInfo method = typeof(ObjectTable).GetMethod("Find", BindingFlags.Static | BindingFlags.NonPublic);
            if (method is null) throw new NotSupportedException("SlimDX のリソース管理 API を読み取れません。");
            return (Func<IntPtr, ComObject>)Delegate.CreateDelegate(typeof(Func<IntPtr, ComObject>), method);
        }
    }

    internal struct SurfaceLease : IDisposable
    {
        public Surface Value { get; }
        private readonly bool OwnsWrapper;

        public SurfaceLease(Surface value, bool ownsWrapper)
        {
            Value = value;
            OwnsWrapper = ownsWrapper;
        }

        public void Dispose()
        {
            if (OwnsWrapper) Value?.Dispose();
        }
    }
}
