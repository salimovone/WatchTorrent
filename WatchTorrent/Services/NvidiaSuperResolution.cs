#if WINDOWS
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
#endif

namespace WatchTorrent.Services
{
    /// <summary>
    /// NVIDIA RTX Video Super Resolution (VSR) apparat va drayver qo'llovini tekshiradi.
    /// Faqat Direct3D11 VideoProcessor NVIDIA VSR kengaytmasini qabul qiladigan GPU'larda true qaytaradi.
    /// </summary>
    public static class NvidiaSuperResolution
    {
        private static readonly Lazy<bool> Supported = new(DetectSupport, LazyThreadSafetyMode.ExecutionAndPublication);

        public static bool IsSupported => Supported.Value;

#if WINDOWS
        private const int NvidiaVendorId = 0x10DE;
        private static readonly Guid NvidiaStreamExtensionGuid = new("D43CE1B3-1F4B-48AC-BAEE-C3C25375E6F7");

        [StructLayout(LayoutKind.Sequential)]
        private struct NvidiaStreamExtension
        {
            public uint Version;
            public uint Method;
            public uint Enable;
        }

        private static bool DetectSupport()
        {
            try
            {
                using var factory = new Factory1();
                if (factory.GetAdapterCount1() == 0) return false;

                using var adapter = factory.GetAdapter1(0);
                var desc = adapter.Description1;
                if ((desc.Flags & AdapterFlags.Software) != 0 || desc.VendorId != NvidiaVendorId)
                {
                    return false;
                }

                using var device = new SharpDX.Direct3D11.Device(
                    adapter,
                    DeviceCreationFlags.VideoSupport | DeviceCreationFlags.BgraSupport);
                using var videoDevice = device.QueryInterface<VideoDevice>();
                using var videoContext = device.ImmediateContext.QueryInterface<VideoContext>();

                var content = new VideoProcessorContentDescription
                {
                    InputFrameFormat = VideoFrameFormat.Progressive,
                    InputFrameRate = new Rational(30, 1),
                    InputWidth = 1280,
                    InputHeight = 720,
                    OutputFrameRate = new Rational(30, 1),
                    OutputWidth = 2560,
                    OutputHeight = 1440,
                    Usage = VideoUsage.PlaybackNormal
                };

                videoDevice.CreateVideoProcessorEnumerator(ref content, out var enumerator);
                if (enumerator == null) return false;

                using (enumerator)
                {
                    videoDevice.CreateVideoProcessor(enumerator, 0, out var processor);
                    if (processor == null) return false;

                    using (processor)
                    {
                        var ext = new NvidiaStreamExtension { Version = 1, Method = 2, Enable = 1 };
                        var size = Marshal.SizeOf<NvidiaStreamExtension>();
                        var ptr = Marshal.AllocHGlobal(size);
                        try
                        {
                            Marshal.StructureToPtr(ext, ptr, false);
                            videoContext.VideoProcessorSetStreamExtension(processor, 0, NvidiaStreamExtensionGuid, size, ptr);
                            return true;
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(ptr);
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
        }
#else
        private static bool DetectSupport() => false;
#endif
    }
}
