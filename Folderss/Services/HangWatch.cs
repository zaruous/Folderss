using System;
using System.Diagnostics;
using System.Threading;

namespace Folderss.Services
{
    /// <summary>
    /// UI 스레드가 오래 응답하지 않으면 기록한다(docs/items/console-resize-hang.md).
    /// 멈춘 동안에는 UI 스레드에서 아무것도 읽을 수 없으므로, 기록할 상태는 호출자가 미리 저장해 둔 값을 쓴다.
    /// </summary>
    public static class HangWatch
    {
        private const int SliceMs = 100;

        /// <param name="post">UI 스레드에 작업을 넣는다(기다리지 않음).</param>
        /// <param name="stopped">UI 스레드가 끝났는지. 끝났으면 감시도 끝낸다.</param>
        /// <param name="log">멈춤 감지·재개를 기록한다(감시 스레드에서 부름).</param>
        public static Thread Start(Action<Action> post, Func<bool> stopped, Action<string> log, int thresholdMs = 2000, int intervalMs = 1000)
        {
            var thread = new Thread(() => Run(post, stopped, log, thresholdMs, intervalMs))
            {
                IsBackground = true,
                Name = "HangWatch"
            };
            thread.Start();
            return thread;
        }

        private static void Run(Action<Action> post, Func<bool> stopped, Action<string> log, int thresholdMs, int intervalMs)
        {
            while (!stopped())
            {
                var answered = new ManualResetEventSlim();
                var elapsed = Stopwatch.StartNew();
                post(answered.Set);

                // 한 번에 기다리지 않고 나눠 센다 — 절전에서 깨어난 직후를 멈춤으로 잘못 기록하지 않게.
                for (var waited = 0; waited < thresholdMs && !answered.Wait(SliceMs); waited += SliceMs) { }

                if (!answered.IsSet && !stopped())
                {
                    log("UI 스레드 응답 없음 감지");
                    while (!answered.Wait(SliceMs))
                    {
                        if (stopped())
                            return;
                    }
                    log(string.Format("UI 스레드 응답 재개(약 {0:0.0}초 멈춤)", elapsed.Elapsed.TotalSeconds));
                }

                Thread.Sleep(intervalMs);
            }
        }
    }
}
