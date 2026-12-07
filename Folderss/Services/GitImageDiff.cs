using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibGit2Sharp;

namespace Folderss.Services
{
    /// <summary>
    /// diff 한쪽(변경 전 또는 후)의 파일 내용. <see cref="Found"/>가 false면 그쪽에 파일이 없다(새 파일의 변경 전, 삭제된 파일의 변경 후).
    /// <see cref="Bytes"/>는 크기 한도를 넘거나 크기만 읽었으면 null이다.
    /// </summary>
    public sealed class GitSideContent
    {
        /// <summary><see cref="GitDiffRequest.OldSide"/>/<see cref="GitDiffRequest.NewSide"/> 값(작업 트리·인덱스·리비전). merge-base는 해시로 풀린 값.</summary>
        public string Side { get; set; }

        /// <summary>이 쪽에서 읽은 경로(저장소 상대 경로, 두 파일 비교는 받은 경로). 이름 변경이면 변경 전은 원래 경로.</summary>
        public string Path { get; set; }

        public bool Found { get; set; }
        public long Size { get; set; }
        public byte[] Bytes { get; set; }

        /// <summary>읽지 못한 이유(권한·git 오류 등). 없으면 null.</summary>
        public string Error { get; set; }

        public static GitSideContent Missing(string side, string path) => new GitSideContent { Side = side, Path = path };
    }

    /// <summary>
    /// Git 창의 이미지 비교(#90): git은 이미지를 "Binary files … differ" 한 줄로만 보이므로, 파일 하나 비교의 양쪽 바이트를
    /// diff와 같은 기준(<see cref="GitDiffRequest.OldSide"/>/<see cref="GitDiffRequest.NewSide"/>)으로 직접 읽어 화면이 그림으로 보인다.
    /// 이 클래스는 판정·읽기·문구만 맡고(WPF 없음), 디코드와 표시는 <c>GitDiffView</c>가 한다.
    /// </summary>
    public static class GitImageDiff
    {
        /// <summary>한쪽이 이보다 크면 그림을 읽지 않고 크기만 보인다.</summary>
        public const long MaxImageBytes = 30L * 1024 * 1024;

        /// <summary>
        /// 폴더 패널 미리보기(<see cref="FilePreviewService.IsImage"/>)가 그림으로 보이는 확장자에 더해, Windows 코덱(WIC)으로 읽히는 것.
        /// webp·jxr은 코덱이 없는 PC에서 디코드에 실패할 수 있다 — 그때는 화면에 실패 문구가 나온다. svg는 텍스트라 diff로 둔다.
        /// </summary>
        private static readonly HashSet<string> ExtraImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".webp", ".jfif", ".jxr", ".wdp", ".dib"
        };

        private static readonly Regex BinaryLine = new Regex(
            @"^Binary files (?:a/.+|/dev/null|.+) and (?:b/.+|/dev/null|.+) differ$", RegexOptions.Compiled);

        /// <summary>그림으로 보일 파일인지(확장자 기준).</summary>
        public static bool IsImagePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.EndsWith("/", StringComparison.Ordinal))
                return false;
            string extension;
            try
            {
                extension = System.IO.Path.GetExtension(path);
            }
            catch (ArgumentException)
            {
                return false;
            }
            return FilePreviewService.IsImage(path) || ExtraImageExtensions.Contains(extension);
        }

        /// <summary>
        /// 파일 하나의 비교이고 그 파일이 이미지인지. 커밋·범위 전체 비교(<see cref="GitDiffRequest.Paths"/> 없음)는 여러 파일이라 텍스트 diff로 둔다.
        /// 이름 변경은 변경 전/후 중 하나라도 이미지면 그림으로 본다.
        /// </summary>
        public static bool IsImageRequest(GitDiffRequest request)
        {
            if (request?.Paths == null || request.Paths.Count == 0 || request.Paths.Count > 2)
                return false;
            var (oldPath, newPath) = SidePaths(request);
            return IsImagePath(newPath) || IsImagePath(oldPath);
        }

        /// <summary>
        /// 양쪽에서 읽을 경로. <see cref="GitDiffRequest.Paths"/>는 [원래 경로, 경로](이름 변경) 또는 [경로]이고,
        /// 두 파일 비교는 [왼쪽, 오른쪽]이다 — 어느 쪽이든 첫 번째가 변경 전, 마지막이 변경 후.
        /// </summary>
        public static (string Old, string New) SidePaths(GitDiffRequest request)
        {
            if (request?.Paths == null || request.Paths.Count == 0)
                return (null, null);
            return (request.Paths[0], request.Paths[request.Paths.Count - 1]);
        }

        /// <summary>
        /// <c>git cat-file</c>에 넘길 객체 지정(<c>HEAD:a.png</c>, 인덱스 <c>:a.png</c>). 작업 트리·빈 쪽(null)은 객체가 아니라 null.
        /// </summary>
        public static string ObjectSpec(string side, string path)
        {
            if (side == null || side == GitDiffCommands.WorkTreeSide || string.IsNullOrEmpty(path))
                return null;
            return side == GitDiffCommands.IndexSide ? ":" + path : side + ":" + path;
        }

        /// <summary>쪽 이름(화면 칸 제목): 작업 트리 / 인덱스 / HEAD / 짧은 해시 / 브랜치 이름.</summary>
        public static string DescribeSide(string side)
        {
            if (side == null)
                return "없음";
            if (side == GitDiffCommands.WorkTreeSide)
                return "작업 트리";
            if (side == GitDiffCommands.IndexSide)
                return "인덱스(스테이지)";
            if (side == GitDiffCommands.Upstream)
                return "upstream";
            if (side.Length == 40 && side.All(Uri.IsHexDigit))
                return side.Substring(0, 7);
            return side;
        }

        /// <summary>바이트 수를 사람이 읽는 크기로(1024 단위, 소수 한 자리).</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double value = bytes;
            var units = new[] { "KB", "MB", "GB", "TB" };
            var unit = -1;
            do
            {
                value /= 1024;
                unit++;
            }
            while (value >= 1024 && unit < units.Length - 1);
            return value.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        /// <summary>양쪽 존재 여부로 본 변경 종류: 새 파일 / 삭제됨 / 변경 / 같음(바이트가 같을 때) / 없음.</summary>
        public static string DescribeChange(GitSideContent oldSide, GitSideContent newSide)
        {
            var hasOld = oldSide?.Found == true;
            var hasNew = newSide?.Found == true;
            if (!hasOld && !hasNew)
                return "양쪽 모두 파일 없음";
            if (!hasOld)
                return "새 파일";
            if (!hasNew)
                return "삭제됨";
            if (oldSide.Bytes != null && newSide.Bytes != null && oldSide.Bytes.AsSpan().SequenceEqual(newSide.Bytes))
                return "내용 같음";
            return "변경";
        }

        /// <summary>
        /// 이미지가 아닌 바이너리의 안내 문구. 예: "바이너리 파일 (12.0 KB → 15.0 KB)", "바이너리 파일 (새 파일, 15.0 KB)".
        /// </summary>
        public static string DescribeBinary(GitSideContent oldSide, GitSideContent newSide)
        {
            var hasOld = oldSide?.Found == true;
            var hasNew = newSide?.Found == true;
            if (hasOld && hasNew)
                return string.Format("바이너리 파일 ({0} → {1})", FormatSize(oldSide.Size), FormatSize(newSide.Size));
            if (hasNew)
                return string.Format("바이너리 파일 (새 파일, {0})", FormatSize(newSide.Size));
            if (hasOld)
                return string.Format("바이너리 파일 (삭제됨, {0})", FormatSize(oldSide.Size));
            return "바이너리 파일";
        }

        /// <summary>diff 텍스트에 git의 "Binary files … differ" 줄이 있는지.</summary>
        public static bool HasBinaryLine(string diffText)
        {
            if (string.IsNullOrEmpty(diffText) || diffText.IndexOf("Binary files ", StringComparison.Ordinal) < 0)
                return false;
            return diffText.Split('\n').Any(line => BinaryLine.IsMatch(line.TrimEnd('\r')));
        }

        /// <summary>
        /// "Binary files … differ" 줄 바로 뒤에 <paramref name="description"/> 줄(<c># </c>로 시작)을 넣는다. 파일 하나 비교에서만 쓴다
        /// (여러 파일이면 어느 줄이 어느 파일인지 크기를 따로 읽어야 해서). 바이너리 줄이 없으면 그대로.
        /// </summary>
        public static string AnnotateBinary(string diffText, string description)
        {
            if (string.IsNullOrEmpty(description) || !HasBinaryLine(diffText))
                return diffText;
            var lines = diffText.Split('\n');
            var output = new StringBuilder(diffText.Length + description.Length + 4);
            for (var i = 0; i < lines.Length; i++)
            {
                output.Append(lines[i]);
                if (BinaryLine.IsMatch(lines[i].TrimEnd('\r')))
                    output.Append('\n').Append("# ").Append(description);
                if (i < lines.Length - 1)
                    output.Append('\n');
            }
            return output.ToString();
        }

        /// <summary>
        /// 변경 전 쪽을 실제로 읽을 리비전. <c>A...B</c>는 두 리비전의 merge-base(해시), 그 밖에는 <see cref="GitDiffRequest.OldSide"/> 그대로.
        /// merge-base를 못 구하면 null(빈 쪽으로 보임).
        /// </summary>
        public static async Task<string> ResolveOldSideAsync(string root, GitDiffRequest request, CancellationToken token)
        {
            if (request.OldSideMergeBaseOf == null)
                return request.OldSide;
            var (a, b) = (request.OldSideMergeBaseOf[0], request.OldSideMergeBaseOf[1]);
            try
            {
                var lib = await Task.Run(() =>
                {
                    using (var repo = new Repository(root))
                    {
                        var left = repo.Lookup(a)?.Peel<Commit>();
                        var right = repo.Lookup(b)?.Peel<Commit>();
                        if (left == null || right == null)
                            throw new NotSupportedException("리비전 없음");
                        return repo.ObjectDatabase.FindMergeBase(left, right)?.Sha;
                    }
                }, token);
                if (lib != null)
                    return lib;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // libgit2로 못 풀면(@{u} 등) git CLI로.
            }
            var result = await GitCommandRunner.RunAsync(root, new[] { "merge-base", a, b }, GitCommandRunner.QueryTimeout, token, readOnly: true);
            return result.Success ? result.StdOut.Trim() : null;
        }

        /// <summary>비교 양쪽 내용을 읽는다(<paramref name="maxBytes"/>를 넘는 쪽은 크기만). 0이면 양쪽 모두 크기만 읽는다.</summary>
        public static async Task<(GitSideContent Old, GitSideContent New)> ReadSidesAsync(string root, GitDiffRequest request, long maxBytes,
            CancellationToken token)
        {
            var (oldPath, newPath) = SidePaths(request);
            var oldSide = await ResolveOldSideAsync(root, request, token);
            // merge-base를 못 구하면 변경 전은 알 수 없음 — 빈 쪽으로 보이면 "새 파일"로 오해하므로 오류로 남긴다.
            var old = request.OldSideMergeBaseOf != null && oldSide == null
                ? new GitSideContent { Side = null, Path = oldPath, Error = "갈라진 지점(merge-base)을 찾지 못했습니다." }
                : await ReadSideAsync(root, oldSide, oldPath, maxBytes, token);
            var @new = await ReadSideAsync(root, request.NewSide, newPath, maxBytes, token);
            return (old, @new);
        }

        /// <summary>
        /// 한쪽 내용. 작업 트리는 파일을 공유 읽기로, 인덱스·리비전은 libgit2(실패 시 <c>git cat-file</c>)로 저장된 바이트 그대로 읽는다
        /// (체크아웃 필터 없음 — LFS 포인터 파일이면 포인터 텍스트가 나온다).
        /// </summary>
        public static async Task<GitSideContent> ReadSideAsync(string root, string side, string path, long maxBytes, CancellationToken token)
        {
            if (side == null || string.IsNullOrEmpty(path))
                return GitSideContent.Missing(side, path);

            if (side == GitDiffCommands.WorkTreeSide)
                return await Task.Run(() => ReadWorkTree(root, side, path, maxBytes), token);

            try
            {
                return await Task.Run(() => ReadObjectLib(root, side, path, maxBytes), token);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // libgit2를 못 쓰거나(DLL·리비전 표기 @{u} 등) 못 찾으면 git CLI로 다시.
            }
            return await ReadObjectCliAsync(root, side, path, maxBytes, token);
        }

        private static GitSideContent ReadWorkTree(string root, string side, string path, long maxBytes)
        {
            var full = string.IsNullOrEmpty(root) || System.IO.Path.IsPathRooted(path)
                ? path
                : System.IO.Path.Combine(root, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists)
                    return GitSideContent.Missing(side, path);
                var content = new GitSideContent { Side = side, Path = path, Found = true, Size = info.Length };
                if (info.Length <= maxBytes)
                {
                    using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var buffer = new MemoryStream((int)info.Length))
                    {
                        stream.CopyTo(buffer);
                        content.Bytes = buffer.ToArray();
                        content.Size = content.Bytes.Length;
                    }
                }
                return content;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return new GitSideContent { Side = side, Path = path, Found = File.Exists(full), Error = ex.Message };
            }
        }

        private static GitSideContent ReadObjectLib(string root, string side, string path, long maxBytes)
        {
            using (var repo = new Repository(root))
            {
                Blob blob;
                if (side == GitDiffCommands.IndexSide)
                {
                    var entry = repo.Index[path];
                    if (entry == null)
                    {
                        // 충돌 중인 경로는 단계 0 항목이 없다 — git cat-file :path도 실패하므로 CLI 결과에 맡긴다.
                        if (repo.Index.Conflicts[path] != null)
                            throw new NotSupportedException("충돌 중인 경로");
                        return GitSideContent.Missing(side, path);
                    }
                    blob = repo.Lookup<Blob>(entry.Id);
                }
                else
                {
                    var commit = repo.Lookup(side)?.Peel<Commit>() ?? throw new NotSupportedException("리비전 없음: " + side);
                    blob = commit[path]?.Target as Blob;
                }
                if (blob == null)
                    return GitSideContent.Missing(side, path);

                var content = new GitSideContent { Side = side, Path = path, Found = true, Size = blob.Size };
                if (blob.Size <= maxBytes)
                {
                    using (var stream = blob.GetContentStream())
                    using (var buffer = new MemoryStream())
                    {
                        stream.CopyTo(buffer);
                        content.Bytes = buffer.ToArray();
                    }
                }
                return content;
            }
        }

        private static async Task<GitSideContent> ReadObjectCliAsync(string root, string side, string path, long maxBytes, CancellationToken token)
        {
            var spec = ObjectSpec(side, path);
            var size = await GitCommandRunner.RunAsync(root, new[] { "cat-file", "-s", spec }, GitCommandRunner.QueryTimeout, token, readOnly: true);
            if (!size.Success)
                return GitSideContent.Missing(side, path);   // 그 리비전·인덱스에 파일이 없음(추가/삭제)
            if (!long.TryParse(size.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length))
                return new GitSideContent { Side = side, Path = path, Found = true, Error = "크기를 읽지 못했습니다." };

            var content = new GitSideContent { Side = side, Path = path, Found = true, Size = length };
            if (length > maxBytes)
                return content;
            var blob = await GitCommandRunner.RunAsync(root, new[] { "cat-file", "blob", spec }, GitCommandRunner.QueryTimeout, token,
                readOnly: true, rawOutput: true);
            if (blob.Success)
                content.Bytes = blob.StdOutBytes ?? new byte[0];
            else
                content.Error = (blob.StdErr ?? string.Empty).Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0)
                                ?? "git cat-file 실패";
            return content;
        }
    }
}
