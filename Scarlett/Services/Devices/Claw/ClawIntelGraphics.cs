using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Abi = Scarlett.Services.Devices.IntelIgclAbi;

namespace Scarlett.Services.Devices
{
    internal static class ClawIntelGraphics
    {
        internal sealed record State(uint? Value, ulong Supported, uint? Scope, string? Error)
        {
            internal bool Ok => Error == null && Value.HasValue;
            internal string Caption(uint feature) => !Ok ? Error ?? "Read driver" :
                (Scope is 0 or 2 ? "Global · " : "") + Abi.Label(feature, Value!.Value);
        }
        private const string Dll = "ControlLib.dll";
        private static readonly object Gate = new();
        private static readonly ConcurrentDictionary<string, State> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static string Key(uint feature, string? exe) => feature + ":" + (exe ?? "");
        internal static State? Cached(uint feature, string? exe) => Cache.TryGetValue(Key(feature,exe),out var s) ? s : null;
        internal static Task<State> ReadAsync(uint feature,string? exe = null) => Task.Run(() => Access(feature,exe,null));
        internal static Task<State> SetAsync(uint feature,uint choice,string? exe = null) => Task.Run(() => Access(feature,exe,choice));
        internal static Task<State> UseGlobalAsync(uint feature,string exe) => Task.Run(() => Access(feature,exe,null,true));
        // A positive PID is obtained from Scarlett's game window, not from a shortcut/launcher path.
        internal static string? Executable(int pid)
        {
            if(pid <= 0 || pid == Environment.ProcessId) return null;
            try
            {
                using var p = Process.GetProcessById(pid);
                string? path = p.MainModule?.FileName;
                string? name = Path.GetFileName(path);
                return Abi.ValidExecutable(name) ? name : null;
            }
            catch { return null; }
        }

        private static State Access(uint feature,string? exe,uint? choice,bool inherit = false)
        {
            lock(Gate)
            {
                State result;
                try
                {
                    if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || !ClawExModel.Current)
                        throw new InvalidOperationException("Requires the MSI Claw EX x64");
                    if (Abi.Labels(feature).Length == 0 || (exe != null && !Abi.ValidExecutable(exe)))
                        throw new InvalidOperationException("Invalid graphics setting or executable");
                    if ((choice.HasValue || inherit) && ClawTweaksIntegration.BlocksNative)
                        throw new InvalidOperationException("Remove Claw Tweaks before changing Scarlett settings");
                    result = AccessDriver(feature,exe,choice,inherit);
                }
                catch(DllNotFoundException) { result = new(null,0,null,"Intel graphics control DLL not installed"); }
                catch(EntryPointNotFoundException) { result = new(null,0,null,"Intel driver API unavailable"); }
                catch(BadImageFormatException) { result = new(null,0,null,"Intel graphics control DLL incompatible"); }
                catch(Exception ex)
                {
                    DebugLogger.Log("[Claw Intel] " + ex.Message);
                    result = new(null,0,null,ex.Message);
                }
                Cache[Key(feature,exe)] = result;
                if (choice.HasValue || inherit)
                {
                    // A game scope switch also affects its other settings. Global writes affect inherited game values.
                    foreach (var key in Cache.Keys)
                        if (!key.Equals(Key(feature,exe),StringComparison.OrdinalIgnoreCase)
                            && (exe == null || key.EndsWith(":" + exe,StringComparison.OrdinalIgnoreCase)))
                            Cache.TryRemove(key,out _);
                }
                return result;
            }
        }

        private static State AccessDriver(uint feature,string? exe,uint? choice,bool inherit)
        {
            var init = new Abi.Init { Size=36, AppVersion=0x00010001 };
            Check(ctlInit(ref init,out var handle),"Initialize Intel graphics");
            if(handle == IntPtr.Zero) throw new InvalidOperationException("Intel graphics handle empty");
            try
            {
                var adapter = FindAdapter(handle);
                var caps = Capabilities(adapter);
                if (!caps.TryGetValue(feature,out var cap) || cap.ValueType != Abi.EnumType)
                    throw new InvalidOperationException("Not supported by the installed Intel driver");
                if (exe != null && cap.PerApp == 0)
                    throw new InvalidOperationException("Driver does not support per-game overrides");
                uint? scope = null;
                uint? oldScope = null;
                if(exe != null)
                {
                    if(!caps.TryGetValue(Abi.Scope,out var scoped) || scoped.ValueType != Abi.EnumType)
                        throw new InvalidOperationException("Driver does not expose game profile scope");
                    scope = oldScope = Query(adapter,Abi.Scope,exe);
                    if(scope > 2) throw new InvalidOperationException("Unknown Intel game profile scope");
                    if(inherit)
                    {
                        if(!Abi.Supports(scoped.SupportedTypes,2)) throw new InvalidOperationException("Driver does not allow restoring global scope");
                        try
                        {
                            Query(adapter,Abi.Scope,exe,2);
                            scope=Query(adapter,Abi.Scope,exe);
                            if(scope!=2) throw new InvalidOperationException("Global game scope not confirmed");
                        }
                        catch
                        {
                            if(oldScope.HasValue) try { Query(adapter,Abi.Scope,exe,oldScope.Value); } catch { DebugLogger.Log("[Claw Intel] Scope rollback not confirmed"); }
                            throw;
                        }
                    }
                    if(choice.HasValue && scope != 1 && !Abi.Supports(scoped.SupportedTypes,1))
                        throw new InvalidOperationException("Driver does not allow enabling a game profile");
                }
                if(choice is uint desired)
                {
                    if(desired >= (uint)Abi.Labels(feature).Length || !Abi.Supports(cap.SupportedTypes,desired))
                        throw new InvalidOperationException("Override not supported by this driver");
                    // The scope is explicitly shown in the UI before a game write.
                    // Save the old stored value as well as the old profile scope for best-effort rollback.
                    uint prior = Query(adapter,feature,exe);
                    bool switched = false, writeAttempted = false;
                    try
                    {
                        if(exe != null && scope != 1)
                        {
                            switched = true;
                            Query(adapter,Abi.Scope,exe,1);
                            scope = Query(adapter,Abi.Scope,exe);
                            if(scope != 1) throw new InvalidOperationException("Game profile scope not confirmed");
                        }
                        writeAttempted = true;
                        Query(adapter,feature,exe,desired);
                        uint actual = Query(adapter,feature,exe);
                        if(actual != desired) throw new InvalidOperationException("Driver did not confirm requested override");
                        if(exe != null && Query(adapter,Abi.Scope,exe) != 1)
                            throw new InvalidOperationException("Game profile scope not confirmed");
                        return new(actual,cap.SupportedTypes,scope,null);
                    }
                    catch
                    {
                        try
                        {
                            if(writeAttempted && Abi.Supports(cap.SupportedTypes,prior)) Query(adapter,feature,exe,prior);
                            if(switched && oldScope.HasValue) Query(adapter,Abi.Scope,exe,oldScope.Value);
                        }
                        catch(Exception rollback) { DebugLogger.Log("[Claw Intel] Rollback not confirmed: " + rollback.Message); }
                        throw;
                    }
                }
                uint value = Query(adapter,feature,exe != null && scope != 1 ? null : exe);
                return new(value,cap.SupportedTypes,scope,null);
            }
            finally { ctlClose(handle); }
        }

        private static IntPtr FindAdapter(IntPtr handle)
        {
            uint count = 0;
            Check(ctlEnumerateDevices(handle,ref count,IntPtr.Zero),"Enumerate Intel GPUs");
            if(count == 0 || count > 32) throw new InvalidOperationException("No usable Intel graphics adapter");
            uint capacity=count;
            IntPtr array = Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
            IntPtr luid = Marshal.AllocHGlobal(8);
            try
            {
                Check(ctlEnumerateDevices(handle,ref count,array),"Read Intel GPU list");
                if(count > capacity) throw new InvalidOperationException("Intel GPU list changed");
                IntPtr matched = IntPtr.Zero;
                for(int i=0;i<(int)count;i++)
                {
                    IntPtr device=Marshal.ReadIntPtr(array,i*IntPtr.Size);
                    if(device == IntPtr.Zero) continue;
                    Marshal.WriteInt64(luid,0);
                    var info=new Abi.Adapter {Size=320,DeviceId=luid,DeviceIdSize=8};
                    if(ctlGetDeviceProperties(device,ref info)!=0) continue;
                    if(info.DeviceType != 1 || info.Vendor != 0x8086 || (info.Flags & 1)==0) continue;
                    if(matched!=IntPtr.Zero) throw new InvalidOperationException("Multiple Intel integrated GPUs; no safe selection");
                    matched=device;
                }
                return matched!=IntPtr.Zero ? matched : throw new InvalidOperationException("Intel integrated GPU not found");
            }
            finally { Marshal.FreeHGlobal(luid); Marshal.FreeHGlobal(array); }
        }

        private static Dictionary<uint,Abi.Detail> Capabilities(IntPtr adapter)
        {
            var args = new Abi.Caps { Size=24 };
            Check(ctlGetSupported3DCapabilities(adapter,ref args),"Read Intel graphics capabilities");
            if(args.Count == 0 || args.Count > 128) throw new InvalidOperationException("No usable Intel graphics capabilities");
            uint capacity=args.Count;
            var bytes = new byte[checked((int)capacity*72)];
            IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes,0,buffer,bytes.Length);
                args.Details=buffer;
                Check(ctlGetSupported3DCapabilities(adapter,ref args),"Read Intel feature list");
                if(args.Count>capacity) throw new InvalidOperationException("Intel graphics capability list changed");
                var result = new Dictionary<uint,Abi.Detail>();
                for(int i=0;i<(int)args.Count;i++)
                {
                    var detail=Marshal.PtrToStructure<Abi.Detail>(IntPtr.Add(buffer,i*72));
                    result[detail.Feature]=detail;
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static uint Query(IntPtr adapter,uint feature,string? exe,uint? value = null)
        {
            IntPtr name=exe==null?IntPtr.Zero:Marshal.StringToHGlobalAnsi(exe);
            try
            {
                var a=new Abi.GetSet { Size=56, Feature=feature, AppName=name, AppLength=(sbyte)(exe?.Length??0),
                    Set=(byte)(value.HasValue?1:0),ValueType=Abi.EnumType,EnumValue=value??0 };
                Check(ctlGetSet3DFeature(adapter,ref a),(value.HasValue?"Set":"Read")+" Intel feature "+feature);
                return a.EnumValue;
            }
            finally { if(name!=IntPtr.Zero) Marshal.FreeHGlobal(name); }
        }
        private static void Check(uint result,string action)
        {
            if(result!=0) throw new InvalidOperationException(action+" failed (0x"+result.ToString("X8")+")");
        }
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlInit(ref Abi.Init args,out IntPtr handle);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlClose(IntPtr handle);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlEnumerateDevices(IntPtr handle,ref uint count,IntPtr devices);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlGetDeviceProperties(IntPtr device,ref Abi.Adapter info);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlGetSupported3DCapabilities(IntPtr device,ref Abi.Caps args);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlGetSet3DFeature(IntPtr device,ref Abi.GetSet args);
    }
}
