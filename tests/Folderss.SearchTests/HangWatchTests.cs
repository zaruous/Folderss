using System;
using System.Collections.Concurrent;
using System.Threading;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    public class HangWatchTests
    {
        [Fact]
        public void BlockedThenResumed_LogsOnceEach()
        {
            var logs = new ConcurrentQueue<string>();
            var stop = false;
            Action pending = null;
            var first = true;
            var thread = HangWatch.Start(
                action =>
                {
                    if (first) { first = false; Volatile.Write(ref pending, action); }
                    else action();
                },
                () => Volatile.Read(ref stop), logs.Enqueue, thresholdMs: 200, intervalMs: 10);

            Assert.True(SpinWait.SpinUntil(() => logs.Count == 1, 5000));
            Thread.Sleep(300); // 계속 멈춰 있어도 다시 기록하지 않는다
            Assert.Single(logs);

            Volatile.Read(ref pending)();
            Assert.True(SpinWait.SpinUntil(() => logs.Count == 2, 5000));
            Volatile.Write(ref stop, true);
            Assert.True(thread.Join(5000));

            var lines = logs.ToArray();
            Assert.Equal(2, lines.Length);
            Assert.Contains("응답 없음", lines[0]);
            Assert.Contains("응답 재개", lines[1]);
        }

        [Fact]
        public void Responsive_LogsNothing()
        {
            var logs = new ConcurrentQueue<string>();
            var stop = false;
            var pings = 0;
            var thread = HangWatch.Start(action => { Interlocked.Increment(ref pings); action(); },
                () => Volatile.Read(ref stop), logs.Enqueue, thresholdMs: 200, intervalMs: 10);

            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref pings) >= 5, 5000));
            Volatile.Write(ref stop, true);
            Assert.True(thread.Join(5000));
            Assert.Empty(logs);
        }

        [Fact]
        public void StoppedWhileBlocked_Ends()
        {
            var logs = new ConcurrentQueue<string>();
            var stop = false;
            var thread = HangWatch.Start(action => { }, () => Volatile.Read(ref stop), logs.Enqueue, thresholdMs: 200, intervalMs: 10);

            Assert.True(SpinWait.SpinUntil(() => logs.Count == 1, 5000));
            Volatile.Write(ref stop, true);
            Assert.True(thread.Join(5000));
            Assert.Single(logs);
        }
    }
}
