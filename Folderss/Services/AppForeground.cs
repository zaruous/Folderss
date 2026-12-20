using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace Folderss.Services
{
    /// <summary>
    /// 사용자가 Folderss를 보고 있는지 판단하고, 아닐 때 할 일을 앱이 다시 활성화될 때까지 미룬다.
    /// 뷰어의 "파일이 외부에서 변경되었습니다" 확인창처럼 사용자의 응답이 필요한 창을
    /// 트레이로 숨었거나 다른 프로그램을 쓰는 동안 띄우지 않기 위해 쓴다.
    /// </summary>
    public static class AppForeground
    {
        private static readonly Dictionary<object, Action> Deferred = new Dictionary<object, Action>();
        private static bool _hooked;

        /// <summary>
        /// 확인창을 지금 띄워도 되는지: 앱 창 하나가 활성(포커스)이고, 기준 창(<paramref name="element"/>가 속한 창)이 보이며 최소화되지 않았다.
        /// </summary>
        public static bool IsUserPresent(DependencyObject element)
        {
            var app = Application.Current;
            if (app == null)
                return true;
            if (!app.Windows.Cast<Window>().Any(w => w.IsActive))
                return false;
            var owner = element != null ? Window.GetWindow(element) : app.MainWindow;
            if (owner == null)
                return true;
            return owner.IsVisible && owner.WindowState != WindowState.Minimized;
        }

        /// <summary>
        /// 앱이 다음에 활성화될 때 <paramref name="action"/>을 한 번 실행한다. 같은 <paramref name="key"/>로 다시 부르면 앞의 것을 바꾼다.
        /// </summary>
        public static void Defer(object key, Action action)
        {
            var app = Application.Current;
            if (app == null || key == null || action == null)
                return;
            if (!_hooked)
            {
                app.Activated += OnAppActivated;
                _hooked = true;
            }
            Deferred[key] = action;
        }

        /// <summary>미뤄 둔 일을 취소한다(뷰어를 닫거나 감시를 멈출 때). 닫힌 뷰어가 붙잡혀 남지 않게 한다.</summary>
        public static void Cancel(object key)
        {
            if (key != null)
                Deferred.Remove(key);
        }

        private static void OnAppActivated(object sender, EventArgs e)
        {
            if (Deferred.Count == 0)
                return;
            var actions = Deferred.Values.ToList();
            Deferred.Clear();
            // 트레이에서 복원되는 중에는 창이 아직 다 그려지지 않았으므로 활성화가 끝난 뒤 실행한다.
            var dispatcher = Application.Current?.Dispatcher;
            foreach (var action in actions)
            {
                if (dispatcher != null)
                    dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, action);
                else
                    action();
            }
        }
    }
}
