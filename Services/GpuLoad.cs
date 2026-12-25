using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RogControl.Services
{
    // The load of the GPU test: RogControl.App.exe started again with '--gpu-load'. A process of its own, because CUDA stays broken in a
    // process whose driver was restarted, and a hung GPU must not take the window with it. No CUDA kit is needed: nvcuda.dll comes
    // with the NVIDIA driver. The method (work in small pieces, compare every result, a helper process) follows GpuCurveLab
    // (src/CudaWorker.cs, src/CudaHelper.cs); the program for the GPU is GpuTestRules.Program.
    //
    // Reads 'share <0..1>' lines, writes the lines GpuTestRules.Checks reads. Ends when the other end closes.
    public static class GpuLoad
    {
        public const string Argument = "--gpu-load";
        const string Dll = "nvcuda.dll";
        const uint Bytes = GpuTestRules.Threads * GpuTestRules.Blocks * 4;
        const double PieceMs = 25, WindowMs = 100;

        [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuInit(uint flags);
        [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuDeviceGet(out int device, int number);
        [DllImport(Dll, EntryPoint = "cuCtxCreate_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuCtxCreate(out IntPtr context, uint flags, int device);
        [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuCtxSynchronize();
        [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuModuleLoadData(out IntPtr module, byte[] image);
        [DllImport(Dll, CharSet = CharSet.Ansi), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuModuleGetFunction(out IntPtr function, IntPtr module, string name);
        [DllImport(Dll, EntryPoint = "cuMemAlloc_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuMemAlloc(out ulong at, UIntPtr size);
        [DllImport(Dll, EntryPoint = "cuMemcpyDtoH_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int cuMemcpyDtoH([Out] uint[] to, ulong from, UIntPtr size);
        [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int cuLaunchKernel(IntPtr function, uint gx, uint gy, uint gz, uint bx, uint by, uint bz, uint shared, IntPtr stream, IntPtr[] arguments, IntPtr extra);

        static volatile int _permille = 1000;
        static volatile bool _end;

        // The whole life of the helper process. Everything the driver gave goes back when the process ends.
        public static void Run()
        {
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            new Thread(Listen) { IsBackground = true }.Start();
            try { Work(output); }
            catch (IOException) { }
            catch (Exception ex)
            {
                try { output.WriteLine("error " + (ex is DllNotFoundException ? "the NVIDIA driver has no CUDA" : ex.Message.Replace('\r', ' ').Replace('\n', ' '))); }
                catch (IOException) { }
            }
        }

        static void Listen()
        {
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            double share;
            while ((line = input.ReadLine()) != null)
                if (line.StartsWith("share ", StringComparison.Ordinal) && double.TryParse(line.Substring(6), NumberStyles.Float, CultureInfo.InvariantCulture, out share))
                    _permille = (int)(Math.Max(0.01, Math.Min(1, share)) * 1000);
            _end = true;
            // The driver may hang: do not wait for it for ever.
            Thread.Sleep(3000);
            Environment.Exit(0);
        }

        static void Must(int code, string what) { if (code != 0) throw new InvalidOperationException(what + " failed (CUDA " + code + ")"); }

        static void Work(TextWriter output)
        {
            int device;
            IntPtr context, module, function;
            ulong buffer;
            Must(cuInit(0), "starting CUDA");
            Must(cuDeviceGet(out device, 0), "finding the GPU");
            Must(cuCtxCreate(out context, 0, device), "opening the GPU");
            Must(cuModuleLoadData(out module, Encoding.ASCII.GetBytes(GpuTestRules.Program() + "\0")), "loading the test program");
            Must(cuModuleGetFunction(out function, module, "check"), "loading the test program");
            Must(cuMemAlloc(out buffer, (UIntPtr)Bytes), "reserving video memory");

            // Pieces of about 25 ms: short enough for a smooth share of the load, and far below the 2 s after which Windows
            // restarts the driver.
            var got = new uint[GpuTestRules.Threads * GpuTestRules.Blocks];
            uint rounds = 200;
            for (int i = 0; i < 4; i++)
            {
                double ms = Piece(function, buffer, rounds);
                rounds = (uint)Math.Max(50, Math.Min(2000000, rounds * Math.Min(20, PieceMs / Math.Max(0.1, ms))));
            }
            output.WriteLine("ok");

            uint[] agreed = null;
            long checks = 0;
            var said = Stopwatch.StartNew();
            while (!_end)
            {
                var window = Stopwatch.StartNew();
                double share = _permille / 1000.0, busy = WindowMs * share;
                do
                {
                    Piece(function, buffer, rounds);
                    Must(cuMemcpyDtoH(got, buffer, (UIntPtr)Bytes), "reading the results");
                    checks++;
                    if (agreed == null) agreed = GpuTestRules.Agreed(got);
                    if (agreed == null || !GpuTestRules.Right(got, agreed)) { output.WriteLine("wrong " + checks); return; }
                }
                while (!_end && window.Elapsed.TotalMilliseconds < busy);
                if (said.ElapsedMilliseconds >= 500) { output.WriteLine("at " + checks); said.Restart(); }
                // Never so long that the parent takes the silence for a hung GPU, or a new share waits.
                double rest = Math.Min(1000, GpuTestRules.Rest(window.Elapsed.TotalMilliseconds, share));
                if (rest >= 1) Thread.Sleep((int)rest);
            }
        }

        static double Piece(IntPtr function, ulong buffer, uint rounds)
        {
            var time = Stopwatch.StartNew();
            GCHandle a = GCHandle.Alloc(buffer, GCHandleType.Pinned), b = GCHandle.Alloc(rounds, GCHandleType.Pinned);
            try
            {
                Must(cuLaunchKernel(function, GpuTestRules.Blocks, 1, 1, GpuTestRules.Threads, 1, 1, 0, IntPtr.Zero, new[] { a.AddrOfPinnedObject(), b.AddrOfPinnedObject() }, IntPtr.Zero), "the calculation");
                Must(cuCtxSynchronize(), "the calculation");
            }
            finally { a.Free(); b.Free(); }
            return time.Elapsed.TotalMilliseconds;
        }
    }
}
