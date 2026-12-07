using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Folderss.Models;
using Folderss.Services;

namespace Folderss.Controls
{
    /// <summary>
    /// unified diff를 줄 단위(변경 전/후 줄 번호, 추가·삭제 색)로 보이는 읽기 전용 뷰. Git 창의 변경 사항·원격 비교·로그와
    /// 두 파일 비교 창(<see cref="FileCompareWindow"/>)이 함께 쓴다.
    /// 비동기 로드는 <see cref="BeginLoad"/>가 준 번호로 <see cref="Complete"/>해야 반영된다 — 빠르게 다른 항목을 고르면 늦게 온 옛 결과는 버린다.
    /// </summary>
    public partial class GitDiffView : UserControl
    {
        /// <summary>한 번에 그리는 최대 줄 수. 넘으면 자르고 안내 줄을 붙인다.</summary>
        public const int MaxLines = 20000;

        private int _requestId;

        /// <summary>현재 보이는 비교. 외부 도구 버튼이 같은 비교를 열 때 쓴다.</summary>
        public GitDiffRequest CurrentRequest { get; private set; }

        /// <summary>"외부 도구로 비교"를 눌렀다. 실행은 저장소·설정을 아는 Git 창이 한다.</summary>
        public event EventHandler ExternalToolRequested;

        /// <summary>사용자가 보기 모드를 바꿨다. Git 창이 <see cref="CurrentRequest"/>를 새 모드로 다시 불러온다.</summary>
        public event EventHandler ViewModeChanged;

        private bool _settingMode;

        /// <summary>
        /// 비교를 주어진 범위(보기 모드)로 다시 읽어 diff 텍스트를 돌려준다(실패는 예외). 호스트 창이 설정하며,
        /// 있으면 "HTML 보고서…" 버튼이 보인다 — 보고서 범위가 화면 보기 모드와 다를 수 있어서 호스트가 다시 실행한다.
        /// </summary>
        public Func<GitDiffRequest, GitDiffViewMode, CancellationToken, Task<string>> TextLoader { get; set; }

        /// <summary>
        /// 변경점만 / 문맥 10줄 / 전체 파일 / 변경 전·후 전체 내용. 콤보 순서가 열거형 순서와 같다. 코드에서 바꿀 때는 <see cref="ViewModeChanged"/>를 내지 않는다(다시 불러오기는 호출 측 몫).
        /// </summary>
        public GitDiffViewMode ViewMode
        {
            get => (GitDiffViewMode)Math.Max(0, ViewModeCombo.SelectedIndex);
            set
            {
                _settingMode = true;
                ViewModeCombo.SelectedIndex = (int)value;
                _settingMode = false;
            }
        }

        public GitDiffView()
        {
            InitializeComponent();
            ViewMode = GitDiffViewMode.ChangesOnly;
            Clear();
        }

        public void Clear(string message = "항목을 선택하면 차이를 보여 줍니다.")
        {
            _requestId++;
            SetRequest(null);
            TitleText.Text = string.Empty;
            ShowSplit(false);
            LineList.ItemsSource = null;
            ShowMessage(message);
        }

        public int BeginLoad(GitDiffRequest request)
        {
            _requestId++;
            SetRequest(request);
            var title = request?.Title ?? string.Empty;
            TitleText.Text = title;
            TitleText.ToolTip = title;
            ShowSplit(false);
            LineList.ItemsSource = null;
            ShowMessage("불러오는 중…");
            return _requestId;
        }

        /// <summary><see cref="LineList"/> Tag 값: 줄 번호 열을 하나만 보인다(XAML DataTrigger가 변경 전 번호 열을 접음).</summary>
        private const string SingleLineNumber = "SingleLineNumber";

        /// <summary>마지막 표시 번호. Clear·BeginLoad·ShowLines마다 바뀌므로, 비동기로 읽은 내용을 보이기 전에 그 사이 다른 표시가 있었는지 확인하는 데 쓴다.</summary>
        public int CurrentRequestId => _requestId;

        /// <summary>diff가 아닌 줄 목록(변경 없는 파일 내용 등)을 바로 보인다. 외부 도구·보기 모드는 숨긴다.</summary>
        public void ShowLines(string title, System.Collections.Generic.List<GitDiffLine> lines, string emptyMessage)
        {
            _requestId++;
            SetRequest(null);
            TitleText.Text = title;
            TitleText.ToolTip = title;
            ShowSplit(false);
            LineList.Tag = SingleLineNumber;   // 파일 내용은 변경 전/후 구분이 없어 번호 열 하나만
            LineList.ItemsSource = lines;
            ShowMessage(lines.Count == 0 ? emptyMessage : null);
        }

        /// <summary>diff 텍스트를 반영한다. 더 새 요청이 있었으면 false를 돌려주고 무시한다.</summary>
        public bool Complete(int requestId, string diffText, string emptyMessage = "차이가 없습니다.")
        {
            if (requestId != _requestId)
                return false;

            var lines = GitOutputParser.ParseDiff(diffText, MaxLines);
            if (ViewMode == GitDiffViewMode.FullContent && lines.Count > 0)
            {
                // 변경 전 / 변경 후 전체 내용을 양옆에 그대로(색 없음). 행을 맞추지 않으므로 두 칸은 따로 스크롤한다.
                var (oldSide, newSide) = GitOutputParser.SplitSides(lines);
                ShowSplit(true);
                LineList.Tag = SingleLineNumber;
                LineList.ItemsSource = oldSide;
                NewLineList.ItemsSource = newSide;
                ShowMessage(null);
                return true;
            }

            ShowSplit(false);
            LineList.Tag = null;
            LineList.ItemsSource = lines;
            ShowMessage(lines.Count == 0 ? emptyMessage : null);
            return true;
        }

        public bool Fail(int requestId, string message)
        {
            if (requestId != _requestId)
                return false;
            ShowSplit(false);
            LineList.ItemsSource = null;
            ShowMessage(message);
            return true;
        }

        /// <summary>오른쪽 칸(변경 후)을 보이거나 숨긴다. 숨길 때는 한 칸 diff 화면으로 돌아간다.</summary>
        private void ShowSplit(bool split)
        {
            HideImages();
            OldPaneLabel.Visibility = PaneSplitter.Visibility = NewPane.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            SplitterColumn.Width = split ? GridLength.Auto : new GridLength(0);
            NewPaneColumn.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            if (split)
            {
                OldPaneLabel.Text = SideLabel("변경 전", CurrentRequest?.OldLabel);
                NewPaneLabel.Text = SideLabel("변경 후", CurrentRequest?.NewLabel);
                OldPaneLabel.ToolTip = OldPaneLabel.Text;
                NewPaneLabel.ToolTip = NewPaneLabel.Text;
            }
            else
            {
                NewLineList.ItemsSource = null;
            }

            static string SideLabel(string side, string label) => string.IsNullOrEmpty(label) ? side : side + ": " + label;
        }

        private void SetRequest(GitDiffRequest request)
        {
            CurrentRequest = request;
            // 외부 도구로 열 수 없는 비교(추적 안 됨, 최초 커밋)는 버튼을 숨긴다.
            ExternalToolButton.Visibility = request?.ExternalSelector != null ? Visibility.Visible : Visibility.Collapsed;
            // 추적 안 되는 파일(빈 쪽 ↔ 파일)은 원래 전체가 추가로 보이므로 보기 모드가 의미 없다. 두 파일 비교(--no-index)는 보인다.
            ViewModeCombo.Visibility = request != null && !(request.NoIndex && request.OldSide == null) ? Visibility.Visible : Visibility.Collapsed;
            ReportButton.Visibility = request != null && TextLoader != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── 이미지 비교(#90) ─────────────────────────────────────────────────

        /// <summary>이보다 픽셀이 많은 그림은 디코드하지 않는다(메모리). 약 1만×1만.</summary>
        private const long MaxImagePixels = 100_000_000;

        /// <summary>긴 변이 이보다 크면 표시용으로 줄여 디코드한다(화면에는 어차피 축소돼 보인다).</summary>
        private const int MaxDecodeEdge = 4096;

        /// <summary>디코드 결과. 실패하면 <see cref="Image"/>가 null이고 <see cref="Error"/>에 이유.</summary>
        private sealed class DecodedImage
        {
            public BitmapSource Image;
            public int PixelWidth;
            public int PixelHeight;
            public string Error;
        }

        /// <summary>
        /// 파일 하나 비교(<see cref="GitImageDiff.IsImageRequest"/>)의 양쪽을 diff와 같은 기준으로 읽어 그림으로 보인다.
        /// 변경 전은 <see cref="GitDiffRequest.OldSide"/>(A...B면 merge-base), 변경 후는 <see cref="GitDiffRequest.NewSide"/>.
        /// 새 파일은 변경 후만, 삭제는 변경 전만 보인다. <paramref name="root"/>는 저장소 루트(두 파일 비교는 null).
        /// </summary>
        public async Task LoadImageDiffAsync(GitDiffRequest diff, string root, CancellationToken token)
        {
            var id = BeginLoad(diff);
            // 그림에는 문맥 줄 수·HTML 보고서가 의미 없다. 외부 도구 버튼은 그대로 둔다(이미지 비교 도구가 있을 수 있음).
            ViewModeCombo.Visibility = Visibility.Collapsed;
            ReportButton.Visibility = Visibility.Collapsed;
            try
            {
                var (oldSide, newSide) = await GitImageDiff.ReadSidesAsync(root, diff, GitImageDiff.MaxImageBytes, token);
                var oldImage = await Task.Run(() => Decode(oldSide), token);
                var newImage = await Task.Run(() => Decode(newSide), token);
                if (id != _requestId)
                    return;

                var showOld = oldSide.Found || oldSide.Error != null;
                var showNew = newSide.Found || newSide.Error != null;
                if (!showOld && !showNew)
                {
                    ShowMessage("양쪽 모두 파일이 없습니다.");
                    return;
                }
                var change = "  — " + GitImageDiff.DescribeChange(oldSide, newSide);
                var renamed = !string.Equals(oldSide.Path, newSide.Path, StringComparison.Ordinal);
                // 두 파일 비교 창(OldLabel/NewLabel 있음)은 양쪽이 모두 작업 트리 파일이라 왼쪽/오른쪽으로 부른다.
                var files = diff.OldLabel != null || diff.NewLabel != null;
                var oldHeader = files ? "왼쪽" : "변경 전 · " + GitImageDiff.DescribeSide(oldSide.Side);
                var newHeader = files ? "오른쪽" : "변경 후 · " + GitImageDiff.DescribeSide(newSide.Side);
                // 변경 종류(새 파일·삭제됨·변경·내용 같음)는 보이는 마지막 칸 제목 끝에 붙인다.
                ShowImages(
                    showOld ? (oldHeader + (showNew ? string.Empty : change), oldSide, oldImage) : default,
                    showNew ? (newHeader + change, newSide, newImage) : default,
                    renamed);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Fail(id, "이미지를 읽지 못했습니다: " + ex.Message);
            }
        }

        /// <summary>
        /// 한 시점(리비전 또는 작업 트리)의 이미지 하나를 보인다 — 로그·브랜치 비교의 "코드" 보기, 변경 없는 파일 보기용.
        /// 늦게 온 결과는 버린다(<see cref="CurrentRequestId"/>).
        /// </summary>
        public async Task LoadImageContentAsync(string title, string root, string side, string path, CancellationToken token)
        {
            _requestId++;
            SetRequest(null);
            TitleText.Text = title;
            TitleText.ToolTip = title;
            ShowSplit(false);
            LineList.ItemsSource = null;
            ShowMessage("불러오는 중…");
            var id = _requestId;
            try
            {
                var content = await GitImageDiff.ReadSideAsync(root, side, path, GitImageDiff.MaxImageBytes, token);
                var image = await Task.Run(() => Decode(content), token);
                if (id != _requestId)
                    return;
                if (!content.Found && content.Error == null)
                {
                    ShowMessage(side == GitDiffCommands.WorkTreeSide ? "작업 트리에 파일이 없습니다." : "이 리비전에서 파일을 찾지 못했습니다.");
                    return;
                }
                ShowImages(default, (GitImageDiff.DescribeSide(side), content, image), false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (id == _requestId)
                    ShowMessage("이미지를 읽지 못했습니다: " + ex.Message);
            }
        }

        private void ShowImages((string Header, GitSideContent Content, DecodedImage Image) old,
            (string Header, GitSideContent Content, DecodedImage Image) @new, bool showFileName)
        {
            LineList.ItemsSource = null;
            ShowMessage(null);
            ImagePane.Visibility = Visibility.Visible;
            var hasOld = old.Content != null;
            var hasNew = @new.Content != null;
            OldImagePanel.Visibility = hasOld ? Visibility.Visible : Visibility.Collapsed;
            NewImagePanel.Visibility = hasNew ? Visibility.Visible : Visibility.Collapsed;
            OldImageColumn.Width = hasOld ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            NewImageColumn.Width = hasNew ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            ImageGapColumn.Width = hasOld && hasNew ? new GridLength(8) : new GridLength(0);
            if (hasOld)
                FillImage(OldImageHeader, OldImageInfo, OldImage, OldImageMessage, old.Header, old.Content, old.Image, showFileName);
            if (hasNew)
                FillImage(NewImageHeader, NewImageInfo, NewImage, NewImageMessage, @new.Header, @new.Content, @new.Image, showFileName);
        }

        private static void FillImage(TextBlock header, TextBlock info, Image image, TextBlock message, string headerText,
            GitSideContent content, DecodedImage decoded, bool showFileName)
        {
            header.Text = headerText;
            header.ToolTip = headerText;
            var parts = new System.Collections.Generic.List<string>();
            if (decoded?.Image != null)
                parts.Add(string.Format("{0} × {1} px", decoded.PixelWidth, decoded.PixelHeight));
            if (content.Found)
                parts.Add(GitImageDiff.FormatSize(content.Size));
            if (showFileName && !string.IsNullOrEmpty(content.Path))
                parts.Add(content.Path);
            info.Text = string.Join(" · ", parts);
            info.ToolTip = content.Path;
            image.Source = decoded?.Image;
            message.Text = decoded?.Image != null ? string.Empty
                : content.Error ?? decoded?.Error ?? (content.Found ? "그림을 보일 수 없습니다." : "파일이 없습니다.");
            message.Visibility = decoded?.Image != null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>그림 칸을 숨기고 그림을 놓는다(메모리). 줄 보기로 바뀌는 모든 경로가 <see cref="ShowSplit"/>를 거쳐 부른다.</summary>
        private void HideImages()
        {
            ImagePane.Visibility = Visibility.Collapsed;
            OldImage.Source = null;
            NewImage.Source = null;
        }

        /// <summary>
        /// 메모리의 바이트를 디코드한다(파일 잠금 없음, <see cref="BitmapCacheOption.OnLoad"/> 후 Freeze — 다른 스레드에서 만들어 UI로 넘긴다).
        /// 너무 크거나 형식을 모르면 이유만 돌려준다. 아이콘처럼 프레임이 여럿이면 가장 큰 것.
        /// </summary>
        private static DecodedImage Decode(GitSideContent content)
        {
            if (content == null || !content.Found || content.Error != null)
                return null;
            if (content.Bytes == null)
            {
                return new DecodedImage
                {
                    Error = string.Format("파일이 너무 커서({0}) 그림을 읽지 않습니다 — 한도 {1}.",
                        GitImageDiff.FormatSize(content.Size), GitImageDiff.FormatSize(GitImageDiff.MaxImageBytes))
                };
            }
            if (content.Bytes.Length == 0)
                return new DecodedImage { Error = "빈 파일입니다." };

            try
            {
                int index = 0, width = 0, height = 0, frameCount;
                using (var probe = new MemoryStream(content.Bytes, false))
                {
                    var decoder = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                        BitmapCacheOption.None);
                    frameCount = decoder.Frames.Count;
                    for (var i = 0; i < frameCount; i++)
                    {
                        var frame = decoder.Frames[i];
                        if ((long)frame.PixelWidth * frame.PixelHeight > (long)width * height)
                        {
                            index = i;
                            width = frame.PixelWidth;
                            height = frame.PixelHeight;
                        }
                    }
                }
                if (width <= 0 || height <= 0)
                    return new DecodedImage { Error = "그림 크기를 읽지 못했습니다." };
                if ((long)width * height > MaxImagePixels)
                    return new DecodedImage { Error = string.Format("그림이 너무 커서({0} × {1} px) 보이지 않습니다.", width, height) };

                BitmapSource image;
                if (frameCount == 1 && Math.Max(width, height) > MaxDecodeEdge)
                {
                    // 큰 그림은 줄여서 디코드(긴 변 기준 한쪽만 지정하면 비율 유지).
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bitmap.StreamSource = new MemoryStream(content.Bytes, false);
                    if (width >= height)
                        bitmap.DecodePixelWidth = MaxDecodeEdge;
                    else
                        bitmap.DecodePixelHeight = MaxDecodeEdge;
                    bitmap.EndInit();
                    image = bitmap;
                }
                else
                {
                    using (var stream = new MemoryStream(content.Bytes, false))
                    {
                        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                            BitmapCacheOption.OnLoad);
                        image = decoder.Frames[index];
                    }
                }
                image.Freeze();
                return new DecodedImage { Image = image, PixelWidth = width, PixelHeight = height };
            }
            catch (OutOfMemoryException)
            {
                return new DecodedImage { Error = "메모리가 부족해 그림을 읽지 못했습니다." };
            }
            catch (Exception ex)
            {
                // 코덱 없음(NotSupportedException — webp 등), 손상(FileFormatException), LFS 포인터처럼 그림이 아닌 내용.
                return new DecodedImage { Error = "그림으로 읽지 못했습니다(형식 미지원 또는 손상): " + ex.Message };
            }
        }

        private void ViewModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_settingMode && CurrentRequest != null)
                ViewModeChanged?.Invoke(this, EventArgs.Empty);
        }

        private async void ReportButton_Click(object sender, RoutedEventArgs e)
        {
            ReportButton.IsEnabled = false;
            try
            {
                await DiffReportExporter.ExportAsync(Window.GetWindow(this), CurrentRequest, ViewMode, TextLoader);
            }
            finally
            {
                ReportButton.IsEnabled = true;
            }
        }

        private void ExternalToolButton_Click(object sender, RoutedEventArgs e)
        {
            ExternalToolRequested?.Invoke(this, EventArgs.Empty);
        }

        private void ShowMessage(string message)
        {
            MessageText.Text = message ?? string.Empty;
            MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void LineList_KeyDown(object sender, KeyEventArgs e)
        {
            // 변경 전/후 전체 내용 보기에서는 두 칸이 같은 처리기를 쓴다.
            var list = (ListBox)sender;
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control || list.SelectedItems.Count == 0)
                return;

            // 선택 순서가 아니라 화면 순서로 복사한다.
            var selected = list.SelectedItems.Cast<GitDiffLine>().ToHashSet();
            var text = string.Join("\r\n", list.Items.Cast<GitDiffLine>().Where(selected.Contains).Select(line => line.Text));
            ClipboardService.TrySetDataObject(text);
            e.Handled = true;
        }
    }
}
