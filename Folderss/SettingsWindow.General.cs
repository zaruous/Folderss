using Folderss.Services;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Folderss
{
    /// <summary>설정 창 "일반" 탭: 프로그램 글꼴·기본 글자 크기. 저장할 때 <see cref="AppFontManager"/>로 바로 적용한다.</summary>
    public partial class SettingsWindow
    {
        private const string ThemeDefaultFontText = "(테마 기본)";
        private const string DefaultFontSizeText = "(기본)";
        private static readonly double[] FontSizeChoices = { 10, 11, 12, 13, 14, 15, 16, 18, 20, 24 };

        private readonly GeneralSettings _workingGeneral = GeneralSettingsService.Current.Clone();

        private void InitializeGeneralPanel()
        {
            GeneralFontFamilyCombo.Items.Add(ThemeDefaultFontText);
            foreach (var name in Fonts.SystemFontFamilies.Select(f => f.Source)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase))
                GeneralFontFamilyCombo.Items.Add(name);
            GeneralFontFamilyCombo.Text = _workingGeneral.FontFamily ?? ThemeDefaultFontText;

            GeneralFontSizeCombo.Items.Add(DefaultFontSizeText);
            foreach (var size in FontSizeChoices)
                GeneralFontSizeCombo.Items.Add(size.ToString(CultureInfo.InvariantCulture));
            GeneralFontSizeCombo.Text = _workingGeneral.FontSize.HasValue
                ? _workingGeneral.FontSize.Value.ToString(CultureInfo.InvariantCulture)
                : DefaultFontSizeText;

            UpdateGeneralFontPreview();
        }

        private void GeneralFont_Changed(object sender, RoutedEventArgs e)
        {
            if (GeneralFontPreview != null)
                UpdateGeneralFontPreview();
        }

        // 편집 가능한 ComboBox는 SelectionChanged 시점에 Text가 아직 이전 값이라 선택 항목을 먼저 본다.
        private static string ComboText(ComboBox combo)
        {
            return (combo.SelectedItem as string ?? combo.Text ?? string.Empty).Trim();
        }

        private void UpdateGeneralFontPreview()
        {
            var family = ReadGeneralFontFamily();
            if (family != null && FindSystemFont(family) != null)
                GeneralFontPreview.FontFamily = new FontFamily(family);
            else if (ThemeManager.CurrentTheme?.Resources[AppFontManager.FontFamilyKey] is FontFamily themeFont)
                GeneralFontPreview.FontFamily = themeFont;   // (테마 기본): 지금 적용된 사용자 글꼴이 아니라 테마 글꼴
            else
                GeneralFontPreview.ClearValue(TextBlock.FontFamilyProperty);

            if (GeneralSettingsService.TryParseFontSize(ReadGeneralFontSizeText(), out var size))
                GeneralFontPreview.FontSize = size;
            else
                GeneralFontPreview.ClearValue(TextBlock.FontSizeProperty);
        }

        /// <summary>입력한 글꼴 이름. 비었거나 "(테마 기본)"이면 null.</summary>
        private string ReadGeneralFontFamily()
        {
            var text = ComboText(GeneralFontFamilyCombo);
            return text.Length == 0 || text == ThemeDefaultFontText ? null : text;
        }

        private string ReadGeneralFontSizeText()
        {
            var text = ComboText(GeneralFontSizeCombo);
            return text == DefaultFontSizeText ? string.Empty : text;
        }

        private static string FindSystemFont(string name)
        {
            return Fonts.SystemFontFamilies.Select(f => f.Source)
                .FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        private bool TryCollectGeneralSettings()
        {
            var family = ReadGeneralFontFamily();
            string installed = null;
            if (family != null && (installed = FindSystemFont(family)) == null)
            {
                MessageBox.Show("설치된 글꼴이 아닙니다: " + family + "\n목록에서 고르거나 " + ThemeDefaultFontText + "을 선택하세요.",
                    "일반 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectTab("General");
                GeneralFontFamilyCombo.Focus();
                return false;
            }

            var sizeText = ReadGeneralFontSizeText();
            double? size = null;
            if (sizeText.Length > 0)
            {
                if (!GeneralSettingsService.TryParseFontSize(sizeText, out var parsed))
                {
                    MessageBox.Show(string.Format("글자 크기는 {0}에서 {1} 사이의 숫자로 입력하세요.",
                            GeneralSettings.MinFontSize, GeneralSettings.MaxFontSize),
                        "일반 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                    SelectTab("General");
                    GeneralFontSizeCombo.Focus();
                    return false;
                }
                size = parsed;
            }

            _workingGeneral.FontFamily = installed;
            _workingGeneral.FontSize = size;
            return true;
        }
    }
}
