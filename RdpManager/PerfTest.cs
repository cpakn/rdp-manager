using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>--perftest: timings of the real main window against tools/test_rdp_server.py (see UiTest).</summary>
    internal static class PerfTest
    {
        public static void Run(string dir)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RDPM_HOME"))) return;
            var f = new MainForm();
            f.Shown += async (s, e) =>
            {
                var log = new StringBuilder();
                try { await f.RunPerfTest(log); } catch (Exception ex) { log.AppendLine("ERROR " + ex); }
                File.WriteAllText(Path.Combine(dir, "perf.txt"), log.ToString());
                f.Close();
            };
            Application.Run(f);
        }
    }

    public sealed partial class MainForm
    {
        internal async Task RunPerfTest(StringBuilder log)
        {
            var me = Process.GetCurrentProcess();
            void Line(string k, double v, string u) => log.AppendLine(k.PadRight(34) + v.ToString("0.0").PadLeft(8) + " " + u);
            async Task Cpu(string what, int ms)
            {
                me.Refresh(); var c0 = me.TotalProcessorTime; var sw = Stopwatch.StartNew();
                await Task.Delay(ms);
                me.Refresh();
                Line("cpu, " + what, (me.TotalProcessorTime - c0).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100, "% of a core");
            }
            Line("start to window", (DateTime.Now - me.StartTime).TotalMilliseconds, "ms");
            await Task.Delay(2500);
            me.Refresh(); Line("memory, idle", me.PrivateMemorySize64 / 1048576.0, "MB");
            await Cpu("idle with backdrop", 6000);

            string[] Mods() { me.Refresh(); return System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(System.Linq.Enumerable.Cast<ProcessModule>(me.Modules), m => m.ModuleName)); }
            var before = Mods();
            for (int i = 0; i < 3; i++)
            {
                string id = _cfg.Connections[i].Id;
                var sw = Stopwatch.StartNew();
                ConnectOrActivate(id);
                double ui = sw.Elapsed.TotalMilliseconds;
                while (!_sessions[id].IsConnected && sw.ElapsedMilliseconds < 9000) await Task.Delay(5);
                Line("connect #" + (i + 1), sw.Elapsed.TotalMilliseconds, "ms (UI blocked " + ui.ToString("0") + ")");
                if (i == 0) log.AppendLine("loaded by the first connect: " + string.Join(" ", System.Linq.Enumerable.Except(Mods(), before)));
                await Task.Delay(1500);
            }
            await Task.Delay(3000);
            await Cpu("3 desktops open", 6000);
            var last = _sessions[_cfg.Connections[2].Id];
            // Bursts of mouse moves; the server logs arrival times on the same clock.
            var sent = new StringBuilder();
            for (int burst = 0; burst < 8; burst++)
            {
                for (int i = 0; i < 40; i++)
                {
                    sent.Append((Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency).ToString("0")).Append(' ');
                    last.DebugMouseMove(100 + i * 3, 100 + burst);
                    await Task.Delay(8);
                }
                await Task.Delay(700);
            }
            log.AppendLine("mouse sent " + sent);
            var t = Stopwatch.StartNew();
            for (int i = 0; i < 30; i++) { Activate(_cfg.Connections[i % 3].Id); Update(); }
            Line("switch desktop", t.Elapsed.TotalMilliseconds / 30, "ms");
            t.Restart();
            for (int i = 0; i < 200; i++) RdpSession.Log("perf");
            Line("one log line", t.Elapsed.TotalMilliseconds / 200, "ms");
            me.Refresh(); Line("memory, 3 desktops", me.PrivateMemorySize64 / 1048576.0, "MB");
            t.Restart(); CloseAllSessions(); Line("close all", t.Elapsed.TotalMilliseconds, "ms");
        }
    }
}
