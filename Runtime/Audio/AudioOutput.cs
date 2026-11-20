using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary> An audio endpoint as Windows sees it. </summary>
    public readonly struct AudioDeviceInfo
    {
        /// <summary> Windows groups the endpoints of one built-in machine under this container. </summary>
        public static readonly Guid LocalMachineContainer = new Guid("00000000-0000-0000-ffff-ffffffffffff");

        public AudioDeviceInfo(string name, Guid containerId, bool isBluetooth)
        {
            Name = name;
            ContainerId = containerId;
            IsBluetooth = isBluetooth;
        }

        /// <summary> Friendly name, e.g. "Headphones (WH-1000XM5)" — the same text Unity's Microphone.devices shows. </summary>
        public readonly string Name;
        /// <summary> Physical device: the headphones output and the headset mic of one headset share it. </summary>
        public readonly Guid ContainerId;
        /// <summary> Bluetooth endpoint (reliable for outputs; BT mics may report the audio DSP instead). </summary>
        public readonly bool IsBluetooth;

        /// <summary> A separate device (headset, USB mic...), not part of the computer itself. </summary>
        public bool IsExternal => ContainerId != Guid.Empty && ContainerId != LocalMachineContainer;

        public bool IsSamePhysicalDevice(AudioDeviceInfo other) => IsExternal && ContainerId == other.ContainerId;
    }

    /// <summary>
    /// Which output device the game's audio actually goes to. Unity has no API for that (nor for choosing it) —
    /// it plays on whatever Windows routes the process to: the default device, or the device set for this app in
    /// Windows' "App volume and device preferences".
    /// <para>
    /// Windows: finds the render devices holding an audio session of THIS process (WASAPI session API, documented),
    /// so per-app routing is reflected; before the game has played anything it reports the default device.
    /// Other platforms: "System default".
    /// </para>
    /// </summary>
    public static class AudioOutput
    {
        public const string SYSTEM_DEFAULT = "System default";

        /// <summary> Friendly name(s) of the device(s) playing this process' audio, e.g. "Headphones (Realtek Audio)". </summary>
        public static string GetDeviceName()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                return Windows.GetDeviceName();
            }
            catch (Exception e)
            {
                typeof(AudioOutput).Log($"[Audio] Output device lookup failed: {e.Message}", LogLevel.Warning);
                return SYSTEM_DEFAULT;
            }
#else
            return SYSTEM_DEFAULT;
#endif
        }

        /// <summary>
        /// The device the game's audio goes to (the one holding this process' session, else the default output).
        /// False when unknown / not Windows.
        /// </summary>
        public static bool TryGetOutputDevice(out AudioDeviceInfo device)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                return Windows.TryGetOutputDevice(out device);
            }
            catch (Exception e)
            {
                typeof(AudioOutput).Log($"[Audio] Output device lookup failed: {e.Message}", LogLevel.Warning);
            }
#endif
            device = default;
            return false;
        }

        /// <summary> Active recording devices with their physical-device grouping. Empty when unknown / not Windows. </summary>
        public static List<AudioDeviceInfo> GetInputDevices()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                return Windows.GetInputDevices();
            }
            catch (Exception e)
            {
                typeof(AudioOutput).Log($"[Audio] Input device lookup failed: {e.Message}", LogLevel.Warning);
            }
#endif
            return new List<AudioDeviceInfo>();
        }

        /// <summary>
        /// Friendly name of Windows' default recording device — the <paramref name="communications"/> one (what voice apps
        /// like Discord/Teams use by default) or the general one. Null when unknown / not Windows.
        /// </summary>
        public static string GetDefaultInputDeviceName(bool communications)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                return Windows.GetDefaultInputDeviceName(communications);
            }
            catch (Exception e)
            {
                typeof(AudioOutput).Log($"[Audio] Default input lookup failed: {e.Message}", LogLevel.Warning);
            }
#endif
            return null;
        }

        /// <summary> True where <see cref="OpenSystemOutputSettings"/> can open something (Windows). </summary>
        public static bool CanOpenSystemOutputSettings =>
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            true;
#else
            false;
#endif

        /// <summary>
        /// Opens Windows' "App volume and device preferences", where the player picks the output (and input) device
        /// for this game. Unity can't switch the output device itself — this is the supported way; Windows reroutes the
        /// game's audio live. <see cref="TryGetOutputDevice"/> reports the new device on the next call.
        /// </summary>
        public static void OpenSystemOutputSettings()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            Application.OpenURL("ms-settings:apps-volume");
#endif
        }

        /// <summary> Unity side of the output: sample rate, speaker mode, DSP buffer (latency). </summary>
        public static string GetUnityConfiguration()
        {
            var config = AudioSettings.GetConfiguration();
            float latencyMs = config.dspBufferSize * 1000f / config.sampleRate;
            return $"{config.sampleRate} Hz, {config.speakerMode}, DSP buffer {config.dspBufferSize} ({latencyMs:0.#} ms)";
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static class Windows
        {
            private const int E_RENDER = 0;
            private const int E_CAPTURE = 1;
            private const int E_CONSOLE = 0;
            private const int E_MULTIMEDIA = 1;
            private const int E_COMMUNICATIONS = 2;
            private const ushort VT_CLSID = 72;
            private static PropertyKey EnumeratorNameKey = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
            private static PropertyKey ContainerIdKey = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
            private const uint DEVICE_STATE_ACTIVE = 0x1;
            private const uint STGM_READ = 0;
            private const uint CLSCTX_ALL = 0x17;
            private const int SESSION_STATE_ACTIVE = 1;
            private const ushort VT_LPWSTR = 31;

            private static readonly Guid IID_AUDIO_SESSION_MANAGER2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            private static PropertyKey FriendlyNameKey = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

            public static string GetDeviceName()
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                try
                {
                    uint processId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                    var active = new List<string>();
                    var idle = new List<string>();

                    Check(enumerator.EnumAudioEndpoints(E_RENDER, DEVICE_STATE_ACTIVE, out var devices));
                    Check(devices.GetCount(out uint count));
                    for (uint i = 0; i < count; i++)
                    {
                        Check(devices.Item(i, out var device));
                        int sessionState = GetProcessSessionState(device, processId);
                        if (sessionState == SESSION_STATE_ACTIVE) active.Add(GetFriendlyName(device));
                        else if (sessionState >= 0) idle.Add(GetFriendlyName(device));
                        Marshal.ReleaseComObject(device);
                    }
                    Marshal.ReleaseComObject(devices);

                    if (active.Count > 0) return string.Join(" + ", active);
                    if (idle.Count > 0) return string.Join(" + ", idle) + " (idle)";

                    // No session yet (nothing played) — Windows will start us on the default device.
                    Check(enumerator.GetDefaultAudioEndpoint(E_RENDER, E_MULTIMEDIA, out var fallback));
                    string name = GetFriendlyName(fallback) + " (default)";
                    Marshal.ReleaseComObject(fallback);
                    return name;
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            public static string GetDefaultInputDeviceName(bool communications)
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(E_CAPTURE, communications ? E_COMMUNICATIONS : E_CONSOLE, out var device) != 0)
                        return null; // No recording device at all.

                    string name = GetFriendlyName(device);
                    Marshal.ReleaseComObject(device);
                    return name;
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            public static bool TryGetOutputDevice(out AudioDeviceInfo info)
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                try
                {
                    uint processId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                    AudioDeviceInfo? idle = null;

                    Check(enumerator.EnumAudioEndpoints(E_RENDER, DEVICE_STATE_ACTIVE, out var devices));
                    Check(devices.GetCount(out uint count));
                    try
                    {
                        for (uint i = 0; i < count; i++)
                        {
                            Check(devices.Item(i, out var device));
                            int sessionState = GetProcessSessionState(device, processId);
                            if (sessionState == SESSION_STATE_ACTIVE)
                            {
                                info = ReadInfo(device);
                                Marshal.ReleaseComObject(device);
                                return true;
                            }
                            if (sessionState >= 0 && idle == null) idle = ReadInfo(device);
                            Marshal.ReleaseComObject(device);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(devices);
                    }

                    if (idle.HasValue)
                    {
                        info = idle.Value;
                        return true;
                    }

                    if (enumerator.GetDefaultAudioEndpoint(E_RENDER, E_MULTIMEDIA, out var fallback) != 0)
                    {
                        info = default;
                        return false;
                    }

                    info = ReadInfo(fallback);
                    Marshal.ReleaseComObject(fallback);
                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            public static List<AudioDeviceInfo> GetInputDevices()
            {
                var result = new List<AudioDeviceInfo>();
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                try
                {
                    Check(enumerator.EnumAudioEndpoints(E_CAPTURE, DEVICE_STATE_ACTIVE, out var devices));
                    Check(devices.GetCount(out uint count));
                    for (uint i = 0; i < count; i++)
                    {
                        Check(devices.Item(i, out var device));
                        result.Add(ReadInfo(device));
                        Marshal.ReleaseComObject(device);
                    }
                    Marshal.ReleaseComObject(devices);
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
                return result;
            }

            private static AudioDeviceInfo ReadInfo(IMMDevice device)
            {
                Check(device.OpenPropertyStore(STGM_READ, out var store));
                try
                {
                    string name = ReadString(store, FriendlyNameKey) ?? "Unknown device";
                    string enumeratorName = ReadString(store, EnumeratorNameKey) ?? "";
                    Guid container = ReadGuid(store, ContainerIdKey);
                    return new AudioDeviceInfo(name, container, enumeratorName.StartsWith("BTH", StringComparison.OrdinalIgnoreCase));
                }
                finally
                {
                    Marshal.ReleaseComObject(store);
                }
            }

            private static string ReadString(IPropertyStore store, PropertyKey key)
            {
                if (store.GetValue(ref key, out var value) != 0) return null;
                try
                {
                    return value.VariantType == VT_LPWSTR ? Marshal.PtrToStringUni(value.Pointer) : null;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }

            private static Guid ReadGuid(IPropertyStore store, PropertyKey key)
            {
                if (store.GetValue(ref key, out var value) != 0) return Guid.Empty;
                try
                {
                    return value.VariantType == VT_CLSID ? (Guid)Marshal.PtrToStructure(value.Pointer, typeof(Guid)) : Guid.Empty;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }

            /// <summary> -1 = no session of this process on the device, otherwise AudioSessionState (0 inactive, 1 active, 2 expired). </summary>
            private static int GetProcessSessionState(IMMDevice device, uint processId)
            {
                var iid = IID_AUDIO_SESSION_MANAGER2;
                Check(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object managerObject));
                var manager = (IAudioSessionManager2)managerObject;
                int result = -1;
                try
                {
                    Check(manager.GetSessionEnumerator(out var sessions));
                    Check(sessions.GetCount(out int count));
                    for (int i = 0; i < count && result != SESSION_STATE_ACTIVE; i++)
                    {
                        Check(sessions.GetSession(i, out object controlObject));
                        var control = (IAudioSessionControl2)controlObject;
                        if (control.GetProcessId(out uint sessionProcess) == 0 && sessionProcess == processId &&
                            control.GetState(out int state) == 0 && state != 2)
                        {
                            result = Math.Max(result, state);
                        }
                        Marshal.ReleaseComObject(control);
                    }
                    Marshal.ReleaseComObject(sessions);
                }
                finally
                {
                    Marshal.ReleaseComObject(manager);
                }
                return result;
            }

            private static string GetFriendlyName(IMMDevice device)
            {
                Check(device.OpenPropertyStore(STGM_READ, out var store));
                try
                {
                    Check(store.GetValue(ref FriendlyNameKey, out var value));
                    try
                    {
                        return value.VariantType == VT_LPWSTR ? Marshal.PtrToStringUni(value.Pointer) : "Unknown device";
                    }
                    finally
                    {
                        PropVariantClear(ref value);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(store);
                }
            }

            private static void Check(int hresult)
            {
                if (hresult != 0) Marshal.ThrowExceptionForHR(hresult);
            }

            [DllImport("ole32.dll")]
            private static extern int PropVariantClear(ref PropVariant value);

            [StructLayout(LayoutKind.Sequential)]
            private struct PropertyKey
            {
                public Guid FormatId;
                public int PropertyId;

                public PropertyKey(Guid formatId, int propertyId)
                {
                    FormatId = formatId;
                    PropertyId = propertyId;
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct PropVariant
            {
                public ushort VariantType;
                public ushort Reserved1, Reserved2, Reserved3;
                public IntPtr Pointer;
                public IntPtr Pointer2;
            }

            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
            private class MMDeviceEnumeratorComObject { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
                [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
                [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
                [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
            }

            [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceCollection
            {
                [PreserveSig] int GetCount(out uint count);
                [PreserveSig] int Item(uint index, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
                [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
                [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
                [PreserveSig] int GetState(out uint state);
            }

            [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IPropertyStore
            {
                [PreserveSig] int GetCount(out uint count);
                [PreserveSig] int GetAt(uint index, out PropertyKey key);
                [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
                [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
                [PreserveSig] int Commit();
            }

            // IAudioSessionManager methods first (COM vtable order), then IAudioSessionManager2.
            [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionManager2
            {
                [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint streamFlags, out IntPtr sessionControl);
                [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint streamFlags, out IntPtr audioVolume);
                [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
                [PreserveSig] int RegisterSessionNotification(IntPtr notification);
                [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
                [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
                [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
            }

            [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionEnumerator
            {
                [PreserveSig] int GetCount(out int count);
                [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
            }

            // IAudioSessionControl methods first (COM vtable order), then IAudioSessionControl2.
            [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionControl2
            {
                [PreserveSig] int GetState(out int state);
                [PreserveSig] int GetDisplayName(out IntPtr name);
                [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eventContext);
                [PreserveSig] int GetIconPath(out IntPtr path);
                [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr eventContext);
                [PreserveSig] int GetGroupingParam(out Guid groupingId);
                [PreserveSig] int SetGroupingParam(ref Guid groupingId, IntPtr eventContext);
                [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
                [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
                [PreserveSig] int GetSessionIdentifier(out IntPtr id);
                [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
                [PreserveSig] int GetProcessId(out uint processId);
                [PreserveSig] int IsSystemSoundsSession();
                [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
            }
        }
#endif
    }
}
