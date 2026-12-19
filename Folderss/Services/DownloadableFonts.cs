using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Folderss.Services
{
    /// <summary>GitHub 릴리스에서 내려받아 쓰는 글꼴 하나(설치 파일에는 넣지 않음).</summary>
    public sealed class DownloadableFont
    {
        /// <summary>글꼴 패밀리 이름(파일 안의 name ID 1). 설정 파일에는 이 이름만 저장한다.</summary>
        public string Name { get; set; }
        public string Version { get; set; }
        /// <summary>GitHub 릴리스 첨부 파일 주소(github.com만 허용 — <see cref="PluginGitHubSource.DownloadAsync"/>).</summary>
        public string Url { get; set; }
        /// <summary>zip의 SHA-256(16진). 앱에 박아 두므로 GitHub 쪽 파일이 바뀌면 설치하지 않는다.</summary>
        public string Sha256 { get; set; }
        public long Size { get; set; }
        /// <summary>zip에 들어 있어야 하는 파일 이름 전부(폴더 없음). 이 밖의 항목이 있으면 설치하지 않는다.</summary>
        public string[] Files { get; set; }
        /// <summary>설정 창 안내 문구.</summary>
        public string Description { get; set; }

        public string FolderName => Name.Replace(" ", string.Empty) + "-" + Version;
    }

    /// <summary>
    /// 내려받아 쓰는 글꼴(<c>%LOCALAPPDATA%\Folderss\fonts\&lt;이름&gt;-&lt;버전&gt;\</c>). OS에 설치하지 않고 파일에서 바로 불러 쓴다.
    /// 받지 않았으면 <see cref="TryCreate"/>가 null을 돌려 테마 글꼴로 보인다(설정값은 그대로 두어, 받은 뒤 다시 켜면 적용).
    /// 받기·검사는 플러그인 설치와 같은 경로(<see cref="PluginGitHubSource"/>: Windows 프록시·내부 인증서 설정, 크기 제한)를 쓰고,
    /// 해시는 GitHub 응답이 아니라 앱에 박아 둔 값과 비교한다.
    /// </summary>
    public static class DownloadableFonts
    {
        private const long MaxEntryBytes = 32L * 1024 * 1024;
        private static readonly string[] Suffixes = { " (내려받음)", " (내려받기 필요)" };

        public static IReadOnlyList<DownloadableFont> All { get; } = new[]
        {
            new DownloadableFont
            {
                Name = "Folderss Sans",
                Version = "1.000",
                Url = "https://github.com/zaruous/Folderss/releases/download/fonts-folderss-sans-1.000/FolderssSans-1.000.zip",
                Sha256 = "e0982a8653b34a5cf552345abed79bf52133bc45a89f42d4152c9f4a94acbbc0",
                Size = 1480046,
                Files = new[] { "FolderssSans-Regular.ttf", "FolderssSans-Bold.ttf", "OFL.txt", "README.md" },
                Description = "Folderss 전용 글꼴. 한글은 나눔고딕, 영문·숫자는 Inter를 바탕으로 굵기를 맞췄고 경로의 \\가 ₩로 보이지 않습니다. SIL OFL 1.1."
            }
        };

        public static string Root { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folderss", "fonts");

        private static readonly Dictionary<string, FontFamily> _cache = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);

        public static DownloadableFont Find(string name) =>
            name == null ? null : All.FirstOrDefault(f => string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

        public static string FolderOf(DownloadableFont font) => Path.Combine(Root, font.FolderName);

        public static bool IsDownloaded(DownloadableFont font) =>
            font != null && font.Files.All(f => File.Exists(Path.Combine(FolderOf(font), f)));

        /// <summary>내려받아 둔 글꼴이면 그 <see cref="FontFamily"/>. 목록에 없거나 아직 받지 않았으면 null.</summary>
        public static FontFamily TryCreate(string name)
        {
            var font = Find(name);
            if (font == null || !IsDownloaded(font))
                return null;
            if (!_cache.TryGetValue(font.Name, out var family))
            {
                // 폴더 URI(끝에 /) + "./#이름" — 폴더 안 TTF에서 같은 패밀리(Regular·Bold)를 모두 찾는다.
                family = new FontFamily(new Uri(FolderOf(font) + Path.DirectorySeparatorChar), "./#" + font.Name);
                _cache[font.Name] = family;
            }
            return family;
        }

        /// <summary>목록 표시 이름: 받았는지에 따라 "(내려받음)"/"(내려받기 필요)"를 붙인다. 목록에 없는 이름은 그대로.</summary>
        public static string ToDisplay(string name)
        {
            var font = Find(name);
            if (font == null)
                return name;
            return font.Name + (IsDownloaded(font) ? Suffixes[0] : Suffixes[1]);
        }

        /// <summary>목록·입력 글자에서 표시용 꼬리표를 뗀 글꼴 이름.</summary>
        public static string FromDisplay(string text)
        {
            if (text == null)
                return null;
            foreach (var suffix in Suffixes)
                if (text.EndsWith(suffix, StringComparison.Ordinal))
                    return text.Substring(0, text.Length - suffix.Length).TrimEnd();
            return text;
        }

        /// <summary>GitHub에서 받아 검사한 뒤 설치한다. 오류는 사람이 읽을 문장의 예외로 던진다.</summary>
        public static async Task DownloadAsync(DownloadableFont font, CancellationToken cancellationToken)
        {
            var temp = Path.Combine(Path.GetTempPath(), "folderss-font-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                var asset = new GitHubReleaseAsset
                {
                    Name = Path.GetFileName(new Uri(font.Url).AbsolutePath),
                    DownloadUrl = font.Url,
                    Size = font.Size,
                    Digest = null   // 해시는 InstallFromZip이 앱에 박아 둔 값으로 검사한다
                };
                try
                {
                    await PluginGitHubSource.DownloadAsync(PluginGitHubSource.SharedClient, asset, temp, cancellationToken);
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("404"))
                {
                    throw new InvalidOperationException("GitHub에 글꼴 파일이 아직 없습니다(404): " + font.Url, ex);
                }
                await Task.Run(() => InstallFromZip(font, temp), cancellationToken);
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// 받은 zip을 검사해 글꼴 폴더에 푼다. SHA-256이 앱에 박아 둔 값과 다르거나, 정해진 파일 밖의 항목(하위 폴더 포함)이 있으면
        /// <see cref="InvalidDataException"/>. 임시 폴더에 다 푼 다음 이름을 바꿔, 중간에 실패해도 반쯤 풀린 폴더가 남지 않게 한다.
        /// </summary>
        public static void InstallFromZip(DownloadableFont font, string zipPath)
        {
            string actual;
            using (var stream = File.OpenRead(zipPath))
                actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            if (!string.Equals(actual, font.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("받은 글꼴 파일의 SHA-256이 Folderss가 알고 있는 값과 다릅니다. 손상되었거나 바뀐 파일일 수 있어 설치하지 않습니다.");

            Directory.CreateDirectory(Root);
            var target = FolderOf(font);
            var staging = Path.Combine(Root, "." + font.FolderName + "-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    var names = archive.Entries.Select(e => e.FullName).ToList();
                    var unexpected = names.Where(n => !font.Files.Contains(n, StringComparer.Ordinal)).ToList();
                    var missing = font.Files.Where(f => !names.Contains(f, StringComparer.Ordinal)).ToList();
                    if (unexpected.Count > 0 || missing.Count > 0 || names.Count != font.Files.Length)
                        throw new InvalidDataException("글꼴 zip의 파일 구성이 예상과 다릅니다. 설치하지 않습니다.");
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Length > MaxEntryBytes)
                            throw new InvalidDataException("글꼴 zip 안의 파일이 너무 큽니다: " + entry.FullName);
                        entry.ExtractToFile(Path.Combine(staging, entry.FullName), overwrite: false);
                    }
                }

                if (Directory.Exists(target))
                {
                    if (IsDownloaded(font))
                        return;                     // 이미 받아 둠(다른 창에서 먼저 받은 경우) — 쓰고 있을 수 있는 파일은 건드리지 않는다
                    Directory.Delete(target, recursive: true);   // 파일이 빠진 불완전한 폴더
                }
                Directory.Move(staging, target);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
