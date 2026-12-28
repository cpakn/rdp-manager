using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RdpManager
{
    internal enum Reach { Unknown, Up, Silent, Refused, NoName }

    /// <summary>
    /// Tells whether each server's RDP port accepts connections, and how fast. Opens a plain TCP
    /// connection and closes it at once: no logon is attempted.
    /// </summary>
    internal sealed class Reachability : IDisposable
    {
        public readonly struct Result
        {
            public readonly Reach State; public readonly int Ms;
            public Result(Reach s, int ms) { State = s; Ms = ms; }

            public string Text => State switch
            {
                Reach.Up => Ms < 1 ? L.T("<1 мс", "<1 ms") : Ms + L.T(" мс", " ms"),
                Reach.Silent => L.T("не отвечает", "not responding"),
                Reach.Refused => L.T("порт закрыт", "port closed"),
                Reach.NoName => L.T("имя не найдено", "name not found"),
                _ => ""
            };
        }

        private const int TimeoutMs = 3000;
        private readonly Dictionary<string, (string target, Result result)> _results = new Dictionary<string, (string, Result)>();
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(16);
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 60000 };
        private readonly Func<IEnumerable<RdpConnection>> _servers;
        private bool _running, _disposed;
        private bool _again = true;   // the very first timing includes .NET warming up, so measure twice

        /// <summary>Raised on the UI thread when a result changed.</summary>
        public event Action Changed;

        public Reachability(Func<IEnumerable<RdpConnection>> servers)
        {
            _servers = servers;
            _timer.Tick += (s, e) => CheckNow();
        }

        public bool Enabled
        {
            get => _timer.Enabled;
            set
            {
                if (_timer.Enabled == value) return;
                _timer.Enabled = value;
                if (value) CheckNow();
                else { _results.Clear(); Changed?.Invoke(); }
            }
        }

        private static string Target(RdpConnection c) => c.Host + ":" + c.Port;

        public Result Get(RdpConnection c) =>
            _results.TryGetValue(c.Id, out var r) && r.target == Target(c) ? r.result : default;

        /// <summary>Call from the UI thread; continuations come back to it.</summary>
        public async void CheckNow()
        {
            if (!_timer.Enabled || _disposed) return;
            if (_running) { _again = true; return; }
            _running = true;
            try
            {
                await Task.WhenAll(_servers().ToList().Select(CheckOne));
            }
            catch (Exception ex) { RdpSession.Log("reachability: " + ex.Message); }
            finally { _running = false; }
            if (_again) { _again = false; CheckNow(); }
        }

        private async Task CheckOne(RdpConnection c)
        {
            string id = c.Id, target = Target(c), host = c.Host;
            int port = c.Port;
            var r = await Task.Run(() => Probe(host, port));
            // One lost packet shouldn't paint a working server red.
            if (r.State == Reach.Silent) r = await Task.Run(() => Probe(host, port));
            if (_disposed || !_timer.Enabled) return;
            _results.TryGetValue(id, out var old);
            _results[id] = (target, r);
            if (old.target != target || old.result.State != r.State || old.result.Ms != r.Ms) Changed?.Invoke();
        }

        private async Task<Result> Probe(string host, int port)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                using var cts = new CancellationTokenSource(TimeoutMs);
                IPAddress[] ips;
                try { ips = await Dns.GetHostAddressesAsync(host, cts.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is SocketException || ex is ArgumentException) { return new Result(Reach.NoName, 0); }
                if (ips.Length == 0) return new Result(Reach.NoName, 0);

                using var tcp = new TcpClient();
                var sw = Stopwatch.StartNew();
                await tcp.ConnectAsync(ips, port, cts.Token).ConfigureAwait(false);
                return new Result(Reach.Up, (int)sw.ElapsedMilliseconds);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return new Result(Reach.Refused, 0); }
            catch (Exception) { return new Result(Reach.Silent, 0); }
            finally { _gate.Release(); }
        }

        public void Dispose() { _disposed = true; _timer.Dispose(); }
    }
}
