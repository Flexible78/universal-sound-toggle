using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ust
{
    public static class PKeys
    {
        public static readonly PROPERTYKEY FriendlyName = new PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        public static readonly PROPERTYKEY DeviceDesc = new PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
        public static readonly PROPERTYKEY FormFactor = new PROPERTYKEY(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
        public static readonly PROPERTYKEY JackSubType = new PROPERTYKEY(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 8);
        public static readonly PROPERTYKEY EndpointGuid = new PROPERTYKEY(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 4);
    }

    /// <summary>One logical render endpoint as reported by Windows Core Audio.</summary>
    public sealed class RawEndpoint
    {
        public string Id;
        public string Name;
        public string Description;
        public DeviceState State;
        public int FormFactor;
        public string JackSubType;

        public bool IsActive { get { return (State & DeviceState.Active) != 0; } }
        public bool IsDisabled { get { return (State & DeviceState.Disabled) != 0; } }

        public override string ToString() { return Name; }
    }

    public sealed class EndpointsChangedEventArgs : EventArgs
    {
        public string Reason;
        public EndpointsChangedEventArgs(string reason) { Reason = reason; }
    }

    /// <summary>
    /// Thin, dependency free wrapper over Windows Core Audio (MMDevice API + IPolicyConfig).
    /// Works on Windows 7 through Windows 11, 32 and 64 bit, any chipset and any audio panel.
    /// </summary>
    public sealed class AudioManager : IDisposable
    {
        private const int STGM_READ = 0;
        private const int VT_LPWSTR = 31;
        private const int VT_BSTR = 8;
        private const int VT_UI4 = 19;
        private const int VT_I4 = 3;

        private readonly IMMDeviceEnumerator _enumerator;
        private NotifySink _sink;
        private bool _disposed;

        public event EventHandler<EndpointsChangedEventArgs> Changed;

        public AudioManager()
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }

        public bool NotificationsActive { get { return _sink != null; } }

        #region Enumeration

        public IList<RawEndpoint> Enumerate(DeviceState stateMask)
        {
            var result = new List<RawEndpoint>();
            IMMDeviceCollection collection = null;
            try
            {
                int hr = _enumerator.EnumAudioEndpoints(EDataFlow.Render, (int)stateMask, out collection);
                if (hr < 0 || collection == null) return result;

                int count;
                if (collection.GetCount(out count) != 0) return result;

                for (int i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        if (collection.Item(i, out device) != 0 || device == null) continue;
                        RawEndpoint endpoint = ReadEndpoint(device);
                        if (endpoint != null) result.Add(endpoint);
                    }
                    finally
                    {
                        Release(device);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Enumerate failed: " + ex.Message);
            }
            finally
            {
                Release(collection);
            }
            return result;
        }

        private RawEndpoint ReadEndpoint(IMMDevice device)
        {
            var endpoint = new RawEndpoint();
            string id;
            if (device.GetId(out id) != 0 || string.IsNullOrEmpty(id)) return null;
            endpoint.Id = id;

            int state;
            if (device.GetState(out state) == 0) endpoint.State = (DeviceState)state;

            endpoint.Name = ReadString(device, PKeys.FriendlyName);
            endpoint.Description = ReadString(device, PKeys.DeviceDesc);
            endpoint.JackSubType = ReadString(device, PKeys.JackSubType);

            int formFactor;
            if (ReadUInt(device, PKeys.FormFactor, out formFactor)) endpoint.FormFactor = formFactor;

            if (string.IsNullOrWhiteSpace(endpoint.Name))
                endpoint.Name = string.IsNullOrWhiteSpace(endpoint.Description) ? "Audio output" : endpoint.Description;

            return endpoint;
        }

        private static string ReadString(IMMDevice device, PROPERTYKEY key)
        {
            IPropertyStore store = null;
            try
            {
                if (device.OpenPropertyStore(STGM_READ, out store) != 0 || store == null) return null;
                PROPVARIANT value;
                if (store.GetValue(ref key, out value) != 0) return null;
                try
                {
                    if (value.vt == VT_LPWSTR) return Marshal.PtrToStringUni(value.pointerValue);
                    if (value.vt == VT_BSTR) return Marshal.PtrToStringBSTR(value.pointerValue);
                    return null;
                }
                finally
                {
                    Native.PropVariantClear(ref value);
                }
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                Release(store);
            }
        }

        private static bool ReadUInt(IMMDevice device, PROPERTYKEY key, out int value)
        {
            value = 0;
            IPropertyStore store = null;
            try
            {
                if (device.OpenPropertyStore(STGM_READ, out store) != 0 || store == null) return false;
                PROPVARIANT prop;
                if (store.GetValue(ref key, out prop) != 0) return false;
                try
                {
                    if (prop.vt == VT_UI4) { value = unchecked((int)prop.uintValue); return true; }
                    if (prop.vt == VT_I4) { value = prop.intValue; return true; }
                    return false;
                }
                finally
                {
                    Native.PropVariantClear(ref prop);
                }
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                Release(store);
            }
        }

        #endregion

        #region Default device

        public string GetDefaultId(ERole role)
        {
            IMMDevice device = null;
            try
            {
                if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, role, out device) < 0 || device == null) return null;
                string id;
                if (device.GetId(out id) != 0) return null;
                return id;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                Release(device);
            }
        }

        /// <summary>Makes <paramref name="deviceId"/> the default for every role (console, multimedia, communications).</summary>
        public bool SetDefault(string deviceId, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(deviceId)) { error = "empty device id"; return false; }

            int hr = int.MinValue;
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                hr = policy.SetDefaultEndpoint(deviceId, ERole.Console);
                if (hr >= 0) hr = policy.SetDefaultEndpoint(deviceId, ERole.Multimedia);
                if (hr >= 0) hr = policy.SetDefaultEndpoint(deviceId, ERole.Communications);
                Release(policy);
            }
            catch (Exception)
            {
                hr = int.MinValue;
            }

            if (hr < 0)
            {
                // Windows 7 / older Vista era audio stack.
                try
                {
                    var policy = (IPolicyConfigVista)new PolicyConfigVistaClient();
                    hr = policy.SetDefaultEndpoint(deviceId, ERole.Console);
                    if (hr >= 0) hr = policy.SetDefaultEndpoint(deviceId, ERole.Multimedia);
                    if (hr >= 0) hr = policy.SetDefaultEndpoint(deviceId, ERole.Communications);
                    Release(policy);
                }
                catch (Exception)
                {
                    hr = int.MinValue;
                }
            }

            if (hr < 0)
            {
                error = hr == int.MinValue
                    ? "the audio policy interface is not available on this Windows build"
                    : "Windows rejected the change (HRESULT 0x" + hr.ToString("X8") + ")";
                return false;
            }

            // Verify: the old app lied about success, we do not.
            for (int attempt = 0; attempt < 10; attempt++)
            {
                string current = GetDefaultId(ERole.Console);
                if (string.Equals(current, deviceId, StringComparison.OrdinalIgnoreCase)) return true;
                Thread.Sleep(80);
            }

            error = "the device did not become the default output";
            return false;
        }

        /// <summary>Shows or hides an audio endpoint (the same switch the legacy control panel uses).</summary>
        public bool SetVisibility(string deviceId, bool visible)
        {
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                int hr = policy.SetEndpointVisibility(deviceId, visible);
                Release(policy);
                return hr >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Notifications

        public void StartNotifications()
        {
            if (_sink != null) return;
            try
            {
                _sink = new NotifySink(this);
                int hr = _enumerator.RegisterEndpointNotificationCallback(_sink);
                if (hr < 0) _sink = null;
            }
            catch (Exception ex)
            {
                _sink = null;
                Log.Write("Notifications unavailable: " + ex.Message);
            }
        }

        internal void RaiseChanged(string reason)
        {
            try
            {
                var handler = Changed;
                if (handler != null) handler(this, new EndpointsChangedEventArgs(reason));
            }
            catch (Exception) { }
        }

        private sealed class NotifySink : IMMNotificationClient
        {
            private readonly AudioManager _owner;
            public NotifySink(AudioManager owner) { _owner = owner; }

            public void OnDeviceStateChanged(string deviceId, int newState) { _owner.RaiseChanged("state"); }
            public void OnDeviceAdded(string deviceId) { _owner.RaiseChanged("added"); }
            public void OnDeviceRemoved(string deviceId) { _owner.RaiseChanged("removed"); }
            public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId)
            {
                if (flow == EDataFlow.Render && role == ERole.Console) _owner.RaiseChanged("default");
            }
            public void OnPropertyValueChanged(string deviceId, PROPERTYKEY key) { _owner.RaiseChanged("property"); }
        }

        #endregion

        public static void OpenSoundPanel()
        {
            try
            {
                System.Diagnostics.Process.Start("rundll32.exe", "shell32.dll,Control_RunDLL mmsys.cpl,,0");
            }
            catch (Exception ex)
            {
                Log.Write("Could not open the Windows sound panel: " + ex.Message);
            }
        }

        private static void Release(object comObject)
        {
            if (comObject == null) return;
            try
            {
                if (Marshal.IsComObject(comObject)) Marshal.ReleaseComObject(comObject);
            }
            catch (Exception) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_sink != null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_sink); }
                catch (Exception) { }
                _sink = null;
            }
            Release(_enumerator);
        }
    }
}