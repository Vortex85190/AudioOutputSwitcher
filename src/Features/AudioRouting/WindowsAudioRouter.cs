using System.Diagnostics;
using System.Runtime.InteropServices;
using SiraUtil.Logging;

namespace AudioOutputSwitcher.Features.AudioRouting;

/// <summary>
/// Raw COM vtable implementation that works reliably under Unity's Mono runtime
/// (where [ComImport] RCW casting throws InvalidCastException).
/// </summary>
internal sealed class WindowsAudioRouter(SiraLog log)
{
    private const string MmDevApiPrefix = @"\\?\SWD#MMDEVAPI#";
    private const string DevInterfaceAudioRender = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const uint ClsCtxAll = 0x17;
    private const int ERender = 0;
    private const int DeviceStateActive = 1;
    private const int RoleConsole = 0;
    private const int RoleMultimedia = 1;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidAudioPolicyConfig21H2 = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly Guid IidAudioPolicyConfigDownlevel = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");
    private static readonly Guid FmtidFriendlyName = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FmtId;
        public uint Pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public nint PwszVal;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(nint self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAudioEndpointsFn(nint self, int dataFlow, int dwStateMask, out nint ppDevices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDefaultAudioEndpointFn(nint self, int dataFlow, int role, out nint ppEndpoint);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CollectionGetCountFn(nint self, out uint pcDevices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CollectionItemFn(nint self, uint nDevice, out nint ppDevice);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DeviceOpenPropertyStoreFn(nint self, int stgmAccess, out nint ppProperties);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DeviceGetIdFn(nint self, out nint ppstrId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PropStoreGetValueFn(nint self, ref PropertyKey key, out PropVariant pv);

    // IUnknown(0..2) + IInspectable(3..5) + 19 methods(6..24) => slot 25 = SetPersistedDefaultAudioEndpoint
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetPersistedDefaultAudioEndpointFn(nint self, uint processId, int flow, int role, nint deviceId);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out nint ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(
        nint activatableClassId,
        ref Guid iid,
        out nint factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WindowsCreateString(string sourceString, uint length, out nint hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(nint hstring);

    public IReadOnlyList<AudioDeviceInfo> GetActivePlaybackDevices()
    {
        var result = new List<AudioDeviceInfo>();
        nint enumPtr = 0;
        nint defaultDevPtr = 0;
        nint colPtr = 0;

        try
        {
            Guid clsid = ClsidMMDeviceEnumerator;
            Guid iid = IidIMMDeviceEnumerator;
            int hr = CoCreateInstance(ref clsid, 0, ClsCtxAll, ref iid, out enumPtr);
            if (hr != 0 || enumPtr == 0)
            {
                log.Error($"CoCreateInstance(MMDeviceEnumerator) failed: 0x{hr:X8}");
                return result;
            }

            string defaultId = string.Empty;
            if (GetVTableDelegate<GetDefaultAudioEndpointFn>(enumPtr, 4)(enumPtr, ERender, RoleConsole, out defaultDevPtr) == 0 && defaultDevPtr != 0)
            {
                defaultId = GetDeviceId(defaultDevPtr) ?? string.Empty;
            }

            hr = GetVTableDelegate<EnumAudioEndpointsFn>(enumPtr, 3)(enumPtr, ERender, DeviceStateActive, out colPtr);
            if (hr != 0 || colPtr == 0)
            {
                log.Error($"EnumAudioEndpoints failed: 0x{hr:X8}");
                return result;
            }

            GetVTableDelegate<CollectionGetCountFn>(colPtr, 3)(colPtr, out uint count);
            var itemFn = GetVTableDelegate<CollectionItemFn>(colPtr, 4);
            var key = new PropertyKey { FmtId = FmtidFriendlyName, Pid = 14 };

            for (uint i = 0; i < count; i++)
            {
                nint devPtr = 0;
                nint storePtr = 0;
                try
                {
                    if (itemFn(colPtr, i, out devPtr) != 0 || devPtr == 0)
                        continue;

                    string? id = GetDeviceId(devPtr);
                    if (string.IsNullOrWhiteSpace(id))
                        continue;

                    string friendlyName = id;
                    if (GetVTableDelegate<DeviceOpenPropertyStoreFn>(devPtr, 4)(devPtr, 0, out storePtr) == 0 && storePtr != 0)
                    {
                        if (GetVTableDelegate<PropStoreGetValueFn>(storePtr, 5)(storePtr, ref key, out PropVariant pv) == 0)
                        {
                            if (pv.Vt == 31 && pv.PwszVal != 0)
                                friendlyName = Marshal.PtrToStringUni(pv.PwszVal) ?? id;
                            PropVariantClear(ref pv);
                        }
                    }

                    result.Add(new AudioDeviceInfo(
                        id,
                        friendlyName,
                        string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
                }
                finally
                {
                    SafeRelease(storePtr);
                    SafeRelease(devPtr);
                }
            }
        }
        catch (Exception ex)
        {
            log.Error($"Failed to enumerate Windows audio playback devices: {ex}");
        }
        finally
        {
            SafeRelease(colPtr);
            SafeRelease(defaultDevPtr);
            SafeRelease(enumPtr);
        }

        return result;
    }

    public bool TrySetBeatSaberOutputDevice(string? endpointId, out string error)
    {
        error = string.Empty;
        nint hClassId = 0;
        nint hDeviceId = 0;
        nint factoryPtr = 0;

        try
        {
            const string className = "Windows.Media.Internal.AudioPolicyConfig";
            int hr = WindowsCreateString(className, (uint)className.Length, out hClassId);
            if (hr != 0)
            {
                error = $"WindowsCreateString(className) failed: 0x{hr:X8}";
                return false;
            }

            Guid iid = IidAudioPolicyConfig21H2;
            hr = RoGetActivationFactory(hClassId, ref iid, out factoryPtr);
            if (hr != 0 || factoryPtr == 0)
            {
                Guid iidFallback = IidAudioPolicyConfigDownlevel;
                hr = RoGetActivationFactory(hClassId, ref iidFallback, out factoryPtr);
            }

            if (hr != 0 || factoryPtr == 0)
            {
                error = $"RoGetActivationFactory failed: 0x{hr:X8}";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(endpointId))
            {
                string swdId = $"{MmDevApiPrefix}{endpointId}{DevInterfaceAudioRender}";
                hr = WindowsCreateString(swdId, (uint)swdId.Length, out hDeviceId);
                if (hr != 0)
                {
                    error = $"WindowsCreateString(deviceId) failed: 0x{hr:X8}";
                    return false;
                }
            }

            var setFn = GetVTableDelegate<SetPersistedDefaultAudioEndpointFn>(factoryPtr, 25);
            uint pid = (uint)Process.GetCurrentProcess().Id;
            int hrMulti = setFn(factoryPtr, pid, ERender, RoleMultimedia, hDeviceId);
            int hrConsole = setFn(factoryPtr, pid, ERender, RoleConsole, hDeviceId);

            if (hrMulti != 0 && hrConsole != 0)
            {
                error = $"SetPersistedDefaultAudioEndpoint failed (Multi=0x{hrMulti:X8}, Console=0x{hrConsole:X8})";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            SafeRelease(factoryPtr);
            if (hDeviceId != 0)
                WindowsDeleteString(hDeviceId);
            if (hClassId != 0)
                WindowsDeleteString(hClassId);
        }
    }

    private static T GetVTableDelegate<T>(nint comPtr, int slot) where T : Delegate
    {
        nint vtable = Marshal.ReadIntPtr(comPtr);
        nint fnPtr = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static void SafeRelease(nint comPtr)
    {
        if (comPtr == 0)
            return;

        try
        {
            GetVTableDelegate<ReleaseFn>(comPtr, 2)(comPtr);
        }
        catch
        {
        }
    }

    private static string? GetDeviceId(nint devPtr)
    {
        int hr = GetVTableDelegate<DeviceGetIdFn>(devPtr, 5)(devPtr, out nint idPtr);
        if (hr != 0 || idPtr == 0)
            return null;

        try
        {
            return Marshal.PtrToStringUni(idPtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(idPtr);
        }
    }
}
