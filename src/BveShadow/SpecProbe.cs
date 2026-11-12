using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using BveShadow.Core;
using Microsoft.Win32;
using SlimDX;
using SlimDX.Direct3D9;
using Dxgi = SlimDX.DXGI;

namespace BveShadow
{
    /// <summary>
    /// 起動時に 1 回だけ、PC の様子 (GPU、VRAM、Direct3D 9 の性能、CPU、メモリ、Windows) を調べます。
    /// BVE の描画のスレッドを止めないよう、拡張機能の読み込み時に別のスレッドで呼びます。
    /// WMI は使いません (遅く、VRAM が 4 GB で頭打ちになるためです)。何もファイルに書きません。
    /// </summary>
    internal static class SpecProbe
    {
        public static PcSpecs Detect()
        {
            var specs = new PcSpecs();
            long start = Stopwatch.GetTimestamp();
            try { ReadDirect3D(specs); } catch (Exception) { specs.CapsRead = false; }
            try { ReadVideoMemory(specs); } catch (Exception) { }
            try { ReadCpu(specs); } catch (Exception) { }
            try { specs.RamMB = ReadRamMB(); } catch (Exception) { }
            try { specs.Windows = ReadWindows(); } catch (Exception) { }
            specs.DetectMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            return specs;
        }

        /// <summary>
        /// 自前の Direct3D 9 で、アダプター 0 (BVE が描くアダプター) の名前と性能を読みます。
        /// 影マップの描画先 (R32F) と深度バッファー (D24X8) を作れるかも確かめます。
        /// </summary>
        private static void ReadDirect3D(PcSpecs specs)
        {
            using (var d3d = new Direct3D())
            {
                if (d3d.AdapterCount <= 0) return;
                AdapterDetails details = d3d.GetAdapterIdentifier(0);
                specs.Gpu.Name = details.Description ?? string.Empty;
                specs.Gpu.VendorId = details.VendorId;
                specs.Gpu.DeviceId = details.DeviceId;

                Capabilities caps = d3d.GetDeviceCaps(0, DeviceType.Hardware);
                specs.PixelShader = caps.PixelShaderVersion.Major * 10 + Math.Max(0, caps.PixelShaderVersion.Minor);
                specs.VertexShader = caps.VertexShaderVersion.Major * 10 + Math.Max(0, caps.VertexShaderVersion.Minor);
                specs.MaxTextureSize = Math.Min(caps.MaxTextureWidth, caps.MaxTextureHeight);

                Format display = d3d.GetAdapterDisplayMode(0).Format;
                specs.FloatTarget = Check(d3d, display, Usage.RenderTarget, ResourceType.Texture, Format.R32F);
                specs.DepthTarget = Check(d3d, display, Usage.DepthStencil, ResourceType.Surface, Format.D24X8);
                specs.CapsRead = true;
            }
        }

        private static bool Check(Direct3D d3d, Format display, Usage usage, ResourceType type, Format format)
        {
            try
            {
                return d3d.CheckDeviceFormat(0, DeviceType.Hardware, display, usage, type, format);
            }
            catch (SlimDXException)
            {
                return false;
            }
        }

        /// <summary>
        /// DXGI で、すべての GPU の専用の VRAM と共有のメモリを読みます。BVE の GPU はベンダーとデバイスの番号で選びます。
        /// DXGI が使えなければ、登録情報 (HardwareInformation.qwMemorySize) から BVE の GPU の VRAM だけを読みます。
        /// </summary>
        private static void ReadVideoMemory(PcSpecs specs)
        {
            bool matched = false;
            try
            {
                using (var factory = new Dxgi.Factory())
                {
                    int count = factory.GetAdapterCount();
                    for (int i = 0; i < count; i++)
                    {
                        using (Dxgi.Adapter adapter = factory.GetAdapter(i))
                        {
                            Dxgi.AdapterDescription description = adapter.Description;
                            // Microsoft Basic Render Driver (ソフトウェアの描画) は数えません。
                            if (description.VendorId == 0x1414 && description.DeviceId == 0x8C) continue;
                            long dedicated = description.DedicatedVideoMemory / (1024 * 1024);
                            long shared = description.SharedSystemMemory / (1024 * 1024);
                            bool same = !matched && description.VendorId == specs.Gpu.VendorId && description.DeviceId == specs.Gpu.DeviceId;
                            if (same)
                            {
                                matched = true;
                                specs.Gpu.DedicatedMB = dedicated;
                                specs.Gpu.SharedMB = shared;
                                continue;
                            }
                            bool listed = false;
                            foreach (GpuAdapterInfo other in specs.OtherGpus)
                                if (other.VendorId == description.VendorId && other.DeviceId == description.DeviceId) listed = true;
                            if (listed) continue;
                            specs.OtherGpus.Add(new GpuAdapterInfo
                            {
                                Name = (description.Description ?? string.Empty).Trim(),
                                VendorId = description.VendorId,
                                DeviceId = description.DeviceId,
                                DedicatedMB = dedicated,
                                SharedMB = shared,
                            });
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            if (!matched) specs.Gpu.DedicatedMB = ReadRegistryVramMB(specs.Gpu.Name);
        }

        /// <summary>ディスプレイ アダプターの登録情報から、名前の同じ GPU の VRAM [MB] を読みます。分からなければ -1 です。</summary>
        private static long ReadRegistryVramMB(string name)
        {
            const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            if (string.IsNullOrWhiteSpace(name)) return -1;
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(ClassKey))
            {
                if (root is null) return -1;
                foreach (string sub in root.GetSubKeyNames())
                {
                    using (RegistryKey key = root.OpenSubKey(sub))
                    {
                        if (key is null) continue;
                        if (!string.Equals((key.GetValue("DriverDesc") as string)?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                        object value = key.GetValue("HardwareInformation.qwMemorySize") ?? key.GetValue("HardwareInformation.MemorySize");
                        long bytes = value is long l ? l : value is int n ? (uint)n : value is byte[] b && b.Length >= 4 ? (b.Length >= 8 ? BitConverter.ToInt64(b, 0) : BitConverter.ToUInt32(b, 0)) : -1;
                        if (bytes > 0) return bytes / (1024 * 1024);
                    }
                }
            }
            return -1;
        }

        private static void ReadCpu(PcSpecs specs)
        {
            specs.LogicalCores = Environment.ProcessorCount;
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                specs.CpuName = ((key?.GetValue("ProcessorNameString") as string) ?? string.Empty).Trim();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        private static long ReadRamMB()
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            return GlobalMemoryStatusEx(ref status) ? (long)(status.TotalPhys / (1024 * 1024)) : -1;
        }

        /// <summary>Windows の名前と build です。build 22000 以降は Windows 11 です (ProductName は 10 のままのため)。</summary>
        private static string ReadWindows()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (key is null) return string.Empty;
                string build = (key.GetValue("CurrentBuildNumber") as string ?? key.GetValue("CurrentBuild") as string ?? string.Empty).Trim();
                int.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number);
                string product = (key.GetValue("ProductName") as string ?? "Windows").Trim();
                if (number >= 22000) product = product.Replace("Windows 10", "Windows 11");
                // 「Windows 11 Pro」の版の部分は省き、名前と build だけにします。
                string name = product.StartsWith("Windows 11", StringComparison.OrdinalIgnoreCase) ? "Windows 11"
                    : product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) ? "Windows 10" : product;
                return number > 0 ? $"{name} ({number})" : name;
            }
        }
    }
}
