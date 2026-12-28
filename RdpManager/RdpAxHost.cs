using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Hosts the Microsoft RDP ActiveX control (mstscax.dll) without generated interop
    /// assemblies. The underlying OCX is accessed via <see cref="Ocx"/> (late-bound dynamic),
    /// which is enough to drive Server/UserName/AdvancedSettings/Connect().
    /// Control events (disconnect reason, fatal errors) arrive through a connection-point sink.
    /// </summary>
    public sealed class RdpAxHost : AxHost
    {
        // MsRdpClient11NotSafeForScripting (Windows Server 2022 / Win10+).
        // "NotSafeForScripting" is required so ClearTextPassword can be set programmatically.
        public const string Clsid_v11 = "1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8";
        public const string Clsid_v10 = "A0C63C30-F08D-4AB4-907C-34905D770C7D";
        public const string Clsid_v9  = "8B918B82-7985-4C24-89DF-C33AD2BBFBCD";

        public RdpAxHost() : base(Clsid_v11) { }
        public RdpAxHost(string clsid) : base(clsid) { }

        /// <summary>The live ActiveX object as a dynamic (IDispatch late binding).</summary>
        public dynamic Ocx
        {
            get
            {
                if (!IsHandleCreated) CreateControl();
                return GetOcx();
            }
        }

        /// <summary>Raised with the control's disconnect reason code (discReason).</summary>
        public event Action<int> Disconnected;
        /// <summary>Raised on a fatal client error (error code).</summary>
        public event Action<int> FatalError;
        /// <summary>Raised on a logon error (lError).</summary>
        public event Action<int> LogonError;
        public event Action LoginComplete;
        /// <summary>The connection is up (raised before the first picture arrives).</summary>
        public event Action Connected;

        public bool EventsAttached => _cookie != null;

        private ConnectionPointCookie _cookie;
        private EventSink _sink;

        protected override void CreateSink()
        {
            try
            {
                _sink = new EventSink(this);
                _cookie = new ConnectionPointCookie(GetOcx(), _sink, typeof(IMsTscAxEvents));
            }
            catch (Exception ex)
            {
                _cookie = null;
                RdpSession.Log("event sink attach failed: " + ex.Message);
            }
        }

        protected override void DetachSink()
        {
            try { _cookie?.Disconnect(); } catch { }
            _cookie = null;
        }

        // Called on the UI thread (the control is apartment-threaded on the form's STA).
        internal void RaiseDisconnected(int reason) => Disconnected?.Invoke(reason);
        internal void RaiseFatal(int code) => FatalError?.Invoke(code);
        internal void RaiseLogonError(int code) => LogonError?.Invoke(code);
        internal void RaiseConnected() => Connected?.Invoke();
        internal void RaiseLoginComplete() => LoginComplete?.Invoke();

        [ClassInterface(ClassInterfaceType.None), ComVisible(true)]
        public sealed class EventSink : IMsTscAxEvents
        {
            private readonly RdpAxHost _owner;
            public EventSink(RdpAxHost owner) { _owner = owner; }
            public void OnConnecting() { }
            public void OnConnected() { Safe(() => _owner.RaiseConnected()); }
            public void OnLoginComplete() { Safe(() => _owner.RaiseLoginComplete()); }
            public void OnDisconnected(int discReason) { Safe(() => _owner.RaiseDisconnected(discReason)); }
            public void OnFatalError(int errorCode) { Safe(() => _owner.RaiseFatal(errorCode)); }
            public void OnWarning(int warningCode) { RdpSession.Log("rdp warning " + warningCode); }
            public void OnLogonError(int lError) { Safe(() => _owner.RaiseLogonError(lError)); }

            private static void Safe(Action a)
            {
                try { a(); } catch (Exception ex) { RdpSession.Log("event handler error: " + ex.Message); }
            }
        }
    }

    /// <summary>Subset of the RDP control's outgoing dispinterface (IMsTscAxEvents).</summary>
    [ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IMsTscAxEvents
    {
        [DispId(1)] void OnConnecting();
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
        [DispId(10)] void OnFatalError(int errorCode);
        [DispId(11)] void OnWarning(int warningCode);
        [DispId(22)] void OnLogonError(int lError);
    }
}
