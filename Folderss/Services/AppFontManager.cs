using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Folderss.Services
{
    /// <summary>
    /// 일반 설정의 글꼴·글자 크기를 모든 창에 적용한다(<see cref="GeneralSettings"/>).
    /// 글꼴은 <c>Application.Resources["AppFontFamily"]</c>에 넣어 테마 사전의 같은 키를 가린다(테마를 바꿔도 유지).
    /// 창에는 자기 FontFamily/FontSize가 지정되지 않은 경우에만 리소스 참조를 걸어, 그 아래 상속되는 글자에 퍼지게 한다.
    /// 값을 직접 지정한 글자(제목 15, 안내 11 등)와 메뉴·툴팁 팝업, 뷰어(WebView2) 안은 바뀌지 않는다.
    /// </summary>
    public static class AppFontManager
    {
        public const string FontFamilyKey = "AppFontFamily";
        public const string FontSizeKey = "AppFontSize";

        private sealed class Applied
        {
            public bool Family;
            public bool Size;
        }

        // 이 클래스가 참조를 건 창만 기억했다가 "기본값"으로 돌릴 때 지운다(창이 스스로 건 참조는 건드리지 않음).
        private static readonly ConditionalWeakTable<Window, Applied> _applied = new ConditionalWeakTable<Window, Applied>();
        private static GeneralSettings _settings = new GeneralSettings();
        private static bool _hooked;
        private static bool _familyActive;

        public static void Apply(GeneralSettings settings)
        {
            _settings = (settings ?? new GeneralSettings()).Clone();
            var resources = Application.Current.Resources;

            // 내려받는 글꼴(DownloadableFonts)이면 받은 파일에서, 아니면 설치된 글꼴 이름으로.
            // 내려받는 글꼴인데 아직 받지 않았으면(파일을 지운 경우 포함) 테마 글꼴로 둔다 — 설정값은 그대로라 받은 뒤 다시 적용된다.
            FontFamily family = null;
            if (_settings.FontFamily != null)
                family = DownloadableFonts.Find(_settings.FontFamily) != null
                    ? DownloadableFonts.TryCreate(_settings.FontFamily)
                    : new FontFamily(_settings.FontFamily);
            _familyActive = family != null;
            if (family != null)
                resources[FontFamilyKey] = family;
            else
                resources.Remove(FontFamilyKey);

            if (_settings.FontSize.HasValue)
                resources[FontSizeKey] = _settings.FontSize.Value;
            else
                resources.Remove(FontSizeKey);

            if (!_hooked)
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((sender, e) => ApplyTo((Window)sender)));
                _hooked = true;
            }

            foreach (Window window in Application.Current.Windows)
                ApplyTo(window);
        }

        private static void ApplyTo(Window window)
        {
            var applied = _applied.GetOrCreateValue(window);
            applied.Family = ApplyProperty(window, Window.FontFamilyProperty, FontFamilyKey, _familyActive, applied.Family);
            applied.Size = ApplyProperty(window, Window.FontSizeProperty, FontSizeKey, _settings.FontSize.HasValue, applied.Size);
        }

        /// <returns>이 클래스가 참조를 걸어 둔 상태면 true.</returns>
        private static bool ApplyProperty(Window window, DependencyProperty property, string key, bool enabled, bool appliedBefore)
        {
            if (enabled)
            {
                if (appliedBefore)
                    return true;
                // XAML·코드에서 창이 직접 정한 값(또는 창이 건 리소스 참조)은 그대로 둔다.
                if (window.ReadLocalValue(property) != DependencyProperty.UnsetValue)
                    return false;
                window.SetResourceReference(property, key);
                return true;
            }

            if (appliedBefore)
                window.ClearValue(property);
            return false;
        }
    }
}
