using System;
using System.Runtime.InteropServices;

namespace SailingGame.Core
{
    /// <summary>
    /// This process's video memory, from DXGI (IDXGIAdapter3.QueryVideoMemoryInfo): used, and how much Windows lets it
    /// have before it starts moving textures out to ordinary memory (a stall). Unity does not report it in a release
    /// build. Windows only; anything going wrong = not available.
    /// </summary>
    public static class VideoMemory
    {
        static bool tried;
        static IntPtr adapter;
        static QueryFn query;

        /// <summary>Megabytes of the graphics card's own memory; false = not known.</summary>
        public static bool Read(out int usedMB, out int budgetMB)
        {
            usedMB = budgetMB = 0;
            try
            {
                if (!tried) { tried = true; Find(); }
                if (query == null || query(adapter, 0, 0, out var i) != 0) return false;
                usedMB = (int)(i.used >> 20);
                budgetMB = (int)(i.budget >> 20);
                return true;
            }
            catch (Exception) { query = null; return false; }
        }

        // The places of the methods in the COM objects' tables are fixed by dxgi.h / dxgi1_4.h
        const int QueryInterface = 0, Release = 2, EnumAdapters = 7, GetDesc = 8, QueryVideoMemoryInfo = 14;

        static void Find()
        {
            var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");    // IDXGIFactory1
            var adapter3Id = new Guid("645967A4-1392-4310-A798-8053CE3E93FD");   // IDXGIAdapter3
            if (CreateDXGIFactory1(ref factoryId, out IntPtr factory) != 0) return;
            var enumerate = Method<EnumFn>(factory, EnumAdapters);
            for (uint n = 0; n < 8 && enumerate(factory, n, out IntPtr a) == 0; n++)
            {
                if (Method<QueryInterfaceFn>(a, QueryInterface)(a, ref adapter3Id, out IntPtr a3) == 0)
                {
                    var q = Method<QueryFn>(a3, QueryVideoMemoryInfo);
                    if (adapter == IntPtr.Zero && IsTheGames(a))
                    {
                        adapter = a3;   // held until the game ends
                        query = q;
                    }
                    else Method<ReleaseFn>(a3, Release)(a3);
                }
                Method<ReleaseFn>(a, Release)(a);
            }
            Method<ReleaseFn>(factory, Release)(factory);
        }

        /// <summary>The card Unity renders on, not the processor's own graphics (DXGI_ADAPTER_DESC: the name, 256 bytes, then the maker's and the card's id).</summary>
        static bool IsTheGames(IntPtr a)
        {
            IntPtr desc = Marshal.AllocHGlobal(512);
            try
            {
                return Method<GetDescFn>(a, GetDesc)(a, desc) == 0
                       && Marshal.ReadInt32(desc, 256) == UnityEngine.SystemInfo.graphicsDeviceVendorID && Marshal.ReadInt32(desc, 260) == UnityEngine.SystemInfo.graphicsDeviceID;
            }
            finally { Marshal.FreeHGlobal(desc); }
        }

        static T Method<T>(IntPtr obj, int slot) where T : class =>
            Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size), typeof(T)) as T;

        [StructLayout(LayoutKind.Sequential)]
        struct Info { public ulong budget, used, available, reserved; }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryInterfaceFn(IntPtr self, ref Guid id, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumFn(IntPtr self, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDescFn(IntPtr self, IntPtr desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryFn(IntPtr self, uint node, int segment, out Info info);
    }
}
