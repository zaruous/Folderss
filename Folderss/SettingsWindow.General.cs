using Folderss.Services;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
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
        private CancellationTokenSource _fontDownload;

        private void InitializeGeneralPanel()
        {
            GeneralFontFamilyCombo.Items.Add(ThemeDefaultFontText);
            // 내려받는 글꼴을 맨 앞에(받았는지 꼬리표와 함께). 같은 이름이 OS에 설치되어 있어도 받은 파일을 쓰므로 설치 목록에서는 뺀다.
            foreach (var font in DownloadableFonts.All)
                GeneralFontFamilyCombo.Items.Add(DownloadableFonts.ToDisplay(font.Name));
            foreach (var name in Fonts.SystemFontFamilies.Select(f => f.Source)
                         .Where(n => DownloadableFonts.Find(n) == null)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase))
                GeneralFontFamilyCombo.Items.Add(name);
            GeneralFontFamilyCombo.Text = _workingGeneral.FontFamily != null
                ? DownloadableFonts.ToDisplay(_workingGeneral.FontFamily)
                : ThemeDefaultFontText;

            GeneralFontSizeCombo.Items.Add(DefaultFontSizeText);
            foreach (var size in FontSizeChoices)
                GeneralFontSizeCombo.Items.Add(size.ToString(CultureInfo.InvariantCulture));
            GeneralFontSizeCombo.Text = _workingGeneral.FontSize.HasValue
                ? _workingGeneral.FontSize.Value.ToString(CultureInfo.InvariantCulture)
                : DefaultFontSizeText;

            for (var count = 1; count <= GeneralSettings.MaxRestoredDrafts; count++)
                GeneralRestoredDraftsCombo.Items.Add(count);
            GeneralRestoredDraftsCombo.SelectedItem = _workingGeneral.RestoredDrafts;

            GeneralCheckUpdateOnStartup.IsChecked = _workingGeneral.CheckUpdateOnStartup;

            UpdateFontDownloadPanel(null);
            Closed += (s, e) => _fontDownload?.Cancel();   // 받는 중에 창을 닫으면 그만 받는다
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
            var resolved = family == null ? null
                : DownloadableFonts.Find(family) != null ? DownloadableFonts.TryCreate(family)   // 받지 않았으면 null → 테마 글꼴
                : FindFont(family) is string installed ? new FontFamily(installed) : null;
            if (resolved != null)
                GeneralFontPreview.FontFamily = resolved;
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
            var text = DownloadableFonts.FromDisplay(ComboText(GeneralFontFamilyCombo));
            return text.Length == 0 || text == ThemeDefaultFontText ? null : text;
        }

        private string ReadGeneralFontSizeText()
        {
            var text = ComboText(GeneralFontSizeCombo);
            return text == DefaultFontSizeText ? string.Empty : text;
        }

        /// <summary>내려받는 글꼴 또는 설치된 글꼴이면 그 정식 이름, 아니면 null.</summary>
        private static string FindFont(string name)
        {
            var downloadable = DownloadableFonts.Find(name);
            if (downloadable != null)
                return downloadable.Name;
            return Fonts.SystemFontFamilies.Select(f => f.Source)
                .FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        // ── 내려받는 글꼴 ───────────────────────────────────────────────

        private void UpdateFontDownloadPanel(string status)
        {
            var font = DownloadableFonts.All[0];
            var downloaded = DownloadableFonts.IsDownloaded(font);
            FontDownloadTitle.Text = font.Name + " " + font.Version;
            FontDownloadDescription.Text = font.Description + string.Format(CultureInfo.InvariantCulture,
                " 설치 파일에 들어 있지 않아 GitHub에서 받습니다({0:0.0}MB).", font.Size / 1024.0 / 1024.0);
            FontDownloadButton.IsEnabled = !downloaded && _fontDownload == null;
            FontDownloadButton.Content = downloaded ? "받음" : _fontDownload != null ? "받는 중…" : "내려받기";
            FontDownloadStatus.ClearValue(TextBlock.ForegroundProperty);
            FontDownloadStatus.Text = status ?? (downloaded
                ? "내려받음: " + DownloadableFonts.FolderOf(font)
                : "아직 받지 않았습니다. 받기 전에 고르면 저장할 수 없습니다.");
        }

        private async void FontDownload_Click(object sender, RoutedEventArgs e)
        {
            var font = DownloadableFonts.All[0];
            if (_fontDownload != null || DownloadableFonts.IsDownloaded(font))
                return;
            _fontDownload = new CancellationTokenSource();
            UpdateFontDownloadPanel("GitHub에서 받는 중… " + font.Url);
            string error = null;
            try
            {
                await DownloadableFonts.DownloadAsync(font, _fontDownload.Token);
            }
            catch (OperationCanceledException)
            {
                error = "받기를 취소했습니다.";
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.IO.InvalidDataException
                                       || ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                error = "받지 못했습니다: " + ex.Message;
            }
            finally
            {
                _fontDownload.Dispose();
                _fontDownload = null;
            }
            if (!IsLoaded)
                return;

            UpdateFontDownloadPanel(error);
            if (error != null)
            {
                FontDownloadStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                return;
            }
            RefreshDownloadableFontItem(font);
        }

        /// <summary>받은 뒤 목록 꼬리표를 "(내려받음)"으로 바꾸고, 그 글꼴을 고르고 있었으면 입력 글자·미리 보기도 갱신한다.</summary>
        private void RefreshDownloadableFontItem(DownloadableFont font)
        {
            var selected = string.Equals(ReadGeneralFontFamily(), font.Name, StringComparison.OrdinalIgnoreCase);
            var display = DownloadableFonts.ToDisplay(font.Name);
            for (var i = 0; i < GeneralFontFamilyCombo.Items.Count; i++)
            {
                if (GeneralFontFamilyCombo.Items[i] is string text
                    && string.Equals(DownloadableFonts.FromDisplay(text), font.Name, StringComparison.OrdinalIgnoreCase))
                {
                    GeneralFontFamilyCombo.Items[i] = display;
                    break;
                }
            }
            if (selected)
            {
                GeneralFontFamilyCombo.SelectedItem = display;
                GeneralFontFamilyCombo.Text = display;
            }
            UpdateGeneralFontPreview();
        }

        private bool TryCollectGeneralSettings()
        {
            var family = ReadGeneralFontFamily();
            string installed = null;
            if (family != null && (installed = FindFont(family)) == null)
            {
                MessageBox.Show("설치된 글꼴이 아닙니다: " + family + "\n목록에서 고르거나 " + ThemeDefaultFontText + "을 선택하세요.",
                    "일반 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectTab("General");
                GeneralFontFamilyCombo.Focus();
                return false;
            }
            var downloadable = DownloadableFonts.Find(installed);
            if (downloadable != null && !DownloadableFonts.IsDownloaded(downloadable))
            {
                MessageBox.Show(downloadable.Name + "은(는) 아직 내려받지 않았습니다.\n글꼴 목록 아래의 [내려받기]를 누른 뒤 저장하세요.",
                    "일반 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectTab("General");
                FontDownloadButton.Focus();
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
            _workingGeneral.CheckUpdateOnStartup = GeneralCheckUpdateOnStartup.IsChecked == true;
            _workingGeneral.RestoredDrafts = (int)GeneralRestoredDraftsCombo.SelectedItem;
            return true;
        }
    }
}
