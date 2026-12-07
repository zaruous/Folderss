using Folderss.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Folderss.SearchTests
{
    /// <summary>
    /// Git 창 이미지 비교(#90): 이미지 판정, 양쪽 경로·객체 지정, 문구, 그리고 실제 git 저장소에서
    /// diff와 같은 기준(작업 트리 ↔ 인덱스, 인덱스 ↔ HEAD, 부모 ↔ 커밋, merge-base ↔ 대상)으로 양쪽 바이트를 읽는지.
    /// </summary>
    public sealed class GitImageDiffTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "folderss-imgdiff-" + Guid.NewGuid().ToString("N"));

        public GitImageDiffTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(_root, true);
            }
            catch { }
        }

        // ── 순수 로직 ──────────────────────────────────────────────────────

        [Theory]
        [InlineData("a.png", true)]
        [InlineData("dir/b.JPG", true)]
        [InlineData("c.jpeg", true)]
        [InlineData("d.gif", true)]
        [InlineData("e.bmp", true)]
        [InlineData("f.ico", true)]
        [InlineData("g.tif", true)]
        [InlineData("h.webp", true)]
        [InlineData("i.svg", false)]   // 텍스트라 diff로
        [InlineData("j.txt", false)]
        [InlineData("png", false)]
        [InlineData("folder.png/", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsImagePath_ByExtension(string path, bool expected)
        {
            Assert.Equal(expected, GitImageDiff.IsImagePath(path));
        }

        [Fact]
        public void IsImageRequest_OnlySingleFileImageRequests()
        {
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.WorkTree("img/a.png")));
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.Staged("b.png", "a.png")));
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.Untracked("new.gif")));
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.CommitFile("abc", new[] { "def" }, "a.jpg", null)));
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.RevisionFile("main", "topic", true, "a.bmp", null)));
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.Files(@"C:\x\a.png", @"C:\y\b.png")));
            // 이름 변경으로 확장자가 바뀌어도 한쪽이 이미지면 그림으로
            Assert.True(GitImageDiff.IsImageRequest(GitDiffCommands.Staged("a.dat", "a.png")));

            Assert.False(GitImageDiff.IsImageRequest(GitDiffCommands.WorkTree("a.txt")));
            Assert.False(GitImageDiff.IsImageRequest(GitDiffCommands.Commit("abc", new[] { "def" })));   // 커밋 전체(여러 파일)
            Assert.False(GitImageDiff.IsImageRequest(GitDiffCommands.Range("@{u}...HEAD")));
            Assert.False(GitImageDiff.IsImageRequest(null));
        }

        [Fact]
        public void SidePaths_FirstIsOldLastIsNew()
        {
            Assert.Equal(("a.png", "a.png"), GitImageDiff.SidePaths(GitDiffCommands.WorkTree("a.png")));
            Assert.Equal(("old.png", "new.png"), GitImageDiff.SidePaths(GitDiffCommands.Staged("new.png", "old.png")));
            Assert.Equal(("old.png", "new.png"), GitImageDiff.SidePaths(GitDiffCommands.CommitFile("h", new[] { "p" }, "new.png", "old.png")));
            Assert.Equal((@"C:\l.png", @"C:\r.png"), GitImageDiff.SidePaths(GitDiffCommands.Files(@"C:\l.png", @"C:\r.png")));
            Assert.Equal(((string)null, (string)null), GitImageDiff.SidePaths(GitDiffCommands.Commit("h", new[] { "p" })));
        }

        [Fact]
        public void Requests_UseSameSidesAsTextDiff()
        {
            // 이미지 비교는 텍스트 diff와 같은 기준을 쓴다 — 요청이 가진 쪽 값을 확인해 둔다.
            var work = GitDiffCommands.WorkTree("a.png");
            Assert.Equal((GitDiffCommands.IndexSide, GitDiffCommands.WorkTreeSide), (work.OldSide, work.NewSide));
            var staged = GitDiffCommands.Staged("a.png", null);
            Assert.Equal(("HEAD", GitDiffCommands.IndexSide), (staged.OldSide, staged.NewSide));
            var untracked = GitDiffCommands.Untracked("a.png");
            Assert.Equal(((string)null, GitDiffCommands.WorkTreeSide), (untracked.OldSide, untracked.NewSide));
            var commit = GitDiffCommands.CommitFile("c1", new[] { "p1", "p2" }, "a.png", null);
            Assert.Equal(("p1", "c1"), (commit.OldSide, commit.NewSide));   // 병합 커밋은 첫 부모
            var root = GitDiffCommands.CommitFile("c1", new string[0], "a.png", null);
            Assert.Equal(((string)null, "c1"), (root.OldSide, root.NewSide));
            var branch = GitDiffCommands.RevisionFile("main", "topic", true, "a.png", null);
            Assert.Equal(new[] { "main", "topic" }, branch.OldSideMergeBaseOf);
            Assert.Equal("topic", branch.NewSide);
        }

        [Fact]
        public void ObjectSpec_IndexRevisionAndWorkTree()
        {
            Assert.Equal(":a/b.png", GitImageDiff.ObjectSpec(GitDiffCommands.IndexSide, "a/b.png"));
            Assert.Equal("HEAD:a.png", GitImageDiff.ObjectSpec("HEAD", "a.png"));
            Assert.Null(GitImageDiff.ObjectSpec(GitDiffCommands.WorkTreeSide, "a.png"));
            Assert.Null(GitImageDiff.ObjectSpec(null, "a.png"));
        }

        [Fact]
        public void DescribeSide_Names()
        {
            Assert.Equal("작업 트리", GitImageDiff.DescribeSide(GitDiffCommands.WorkTreeSide));
            Assert.Equal("인덱스(스테이지)", GitImageDiff.DescribeSide(GitDiffCommands.IndexSide));
            Assert.Equal("HEAD", GitImageDiff.DescribeSide("HEAD"));
            Assert.Equal("0123456", GitImageDiff.DescribeSide("0123456789abcdef0123456789abcdef01234567"));
            Assert.Equal("feature/x", GitImageDiff.DescribeSide("feature/x"));
        }

        [Theory]
        [InlineData(0, "0 B")]
        [InlineData(1023, "1023 B")]
        [InlineData(1024, "1.0 KB")]
        [InlineData(12 * 1024 + 300, "12.3 KB")]
        [InlineData(5L * 1024 * 1024, "5.0 MB")]
        public void FormatSize_Units(long bytes, string expected)
        {
            Assert.Equal(expected, GitImageDiff.FormatSize(bytes));
        }

        [Fact]
        public void DescribeChangeAndBinary()
        {
            var old = new GitSideContent { Found = true, Size = 2048, Bytes = new byte[] { 1, 2 } };
            var same = new GitSideContent { Found = true, Size = 2048, Bytes = new byte[] { 1, 2 } };
            var changed = new GitSideContent { Found = true, Size = 3072, Bytes = new byte[] { 1, 3 } };
            var missing = GitSideContent.Missing(null, "a.png");

            Assert.Equal("새 파일", GitImageDiff.DescribeChange(missing, changed));
            Assert.Equal("삭제됨", GitImageDiff.DescribeChange(old, missing));
            Assert.Equal("변경", GitImageDiff.DescribeChange(old, changed));
            Assert.Equal("내용 같음", GitImageDiff.DescribeChange(old, same));

            Assert.Equal("바이너리 파일 (2.0 KB → 3.0 KB)", GitImageDiff.DescribeBinary(old, changed));
            Assert.Equal("바이너리 파일 (새 파일, 3.0 KB)", GitImageDiff.DescribeBinary(missing, changed));
            Assert.Equal("바이너리 파일 (삭제됨, 2.0 KB)", GitImageDiff.DescribeBinary(old, missing));
        }

        [Fact]
        public void AnnotateBinary_InsertsAfterBinaryLineOnly()
        {
            var diff = "diff --git a/x.bin b/x.bin\nindex 1..2 100644\nBinary files a/x.bin and b/x.bin differ\n";
            Assert.True(GitImageDiff.HasBinaryLine(diff));
            Assert.Equal("diff --git a/x.bin b/x.bin\nindex 1..2 100644\nBinary files a/x.bin and b/x.bin differ\n# 바이너리 파일 (1 B → 2 B)\n",
                GitImageDiff.AnnotateBinary(diff, "바이너리 파일 (1 B → 2 B)"));

            var added = "Binary files /dev/null and b/x.bin differ";
            Assert.Equal(added + "\n# d", GitImageDiff.AnnotateBinary(added, "d"));

            // hunk 안의 비슷한 글은 바이너리 줄이 아니다
            var text = "@@ -1 +1 @@\n-Binary files are big\n+Binary files are small\n";
            Assert.False(GitImageDiff.HasBinaryLine(text));
            Assert.Equal(text, GitImageDiff.AnnotateBinary(text, "d"));
        }

        // ── 실제 git 저장소 ────────────────────────────────────────────────

        private static async Task<string> Git(string repo, params string[] args)
        {
            var result = await GitCommandRunner.RunAsync(repo, args, GitCommandRunner.QueryTimeout, CancellationToken.None);
            Assert.True(result.Success, string.Join(" ", args) + "\n" + result.StdErr);
            return result.StdOut;
        }

        private async Task<string> InitAsync()
        {
            var repo = Path.Combine(_root, "repo");
            Directory.CreateDirectory(repo);
            await Git(repo, "init", "-q", "-b", "main");
            await Git(repo, "config", "user.name", "테스터");
            await Git(repo, "config", "user.email", "t@example.com");
            await Git(repo, "config", "commit.gpgsign", "false");
            await Git(repo, "config", "core.autocrlf", "false");
            return repo;
        }

        /// <summary>PNG 서명으로 시작하는 바이너리(NUL 포함) — git이 바이너리로 본다. 디코드는 화면 쪽이라 여기서는 바이트만 비교.</summary>
        private static byte[] Png(byte marker, int length = 64)
        {
            var bytes = new byte[length];
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
            for (var i = 8; i < length; i++)
                bytes[i] = (byte)(i % 3 == 0 ? 0 : marker);
            return bytes;
        }

        private static void Write(string repo, string path, byte[] bytes)
        {
            var full = Path.Combine(repo, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, bytes);
        }

        private static async Task<(GitSideContent Old, GitSideContent New)> Read(string repo, GitDiffRequest request, long max = GitImageDiff.MaxImageBytes)
            => await GitImageDiff.ReadSidesAsync(repo, request, max, CancellationToken.None);

        private static async Task<string[]> Parents(string repo, string hash) =>
            (await Git(repo, "rev-list", "--parents", "-n", "1", hash)).Trim().Split(' ').Skip(1).ToArray();

        [SkippableFact]
        public async Task RealGit_ReadsBothSides_ForWorkTreeStagedUntrackedDeleted()
        {
            Skip.If(GitCommandRunner.FindGit() == null, "git이 설치되어 있지 않음");
            var repo = await InitAsync();
            var v1 = Png(1);
            var v2 = Png(2, 80);
            var v3 = Png(3, 96);
            Write(repo, "img/a.png", v1);
            Write(repo, "gone.png", v1);
            await Git(repo, "add", ".");
            await Git(repo, "commit", "-q", "-m", "first");

            // 스테이지된 변경(HEAD v1 → 인덱스 v2) + 작업 트리 변경(인덱스 v2 → 작업 트리 v3)
            Write(repo, "img/a.png", v2);
            await Git(repo, "add", "img/a.png");
            Write(repo, "img/a.png", v3);

            var (wOld, wNew) = await Read(repo, GitDiffCommands.WorkTree("img/a.png"));
            Assert.Equal(v2, wOld.Bytes);
            Assert.Equal(v3, wNew.Bytes);
            Assert.Equal(GitDiffCommands.IndexSide, wOld.Side);
            Assert.Equal("변경", GitImageDiff.DescribeChange(wOld, wNew));

            var (sOld, sNew) = await Read(repo, GitDiffCommands.Staged("img/a.png", null));
            Assert.Equal(v1, sOld.Bytes);
            Assert.Equal(v2, sNew.Bytes);
            Assert.Equal(v1.Length, sOld.Size);

            // 추적 안 되는 새 이미지: 변경 전 없음
            Write(repo, "new.gif", v1);
            var (uOld, uNew) = await Read(repo, GitDiffCommands.Untracked("new.gif"));
            Assert.False(uOld.Found);
            Assert.Equal(v1, uNew.Bytes);
            Assert.Equal("새 파일", GitImageDiff.DescribeChange(uOld, uNew));

            // 작업 트리에서 삭제: 변경 후 없음
            File.Delete(Path.Combine(repo, "gone.png"));
            var (dOld, dNew) = await Read(repo, GitDiffCommands.WorkTree("gone.png"));
            Assert.Equal(v1, dOld.Bytes);
            Assert.False(dNew.Found);
            Assert.Equal("삭제됨", GitImageDiff.DescribeChange(dOld, dNew));

            // 크기만(0): 바이트 없이 크기 — 이미지 아닌 바이너리 안내용
            var (zOld, zNew) = await Read(repo, GitDiffCommands.WorkTree("img/a.png"), 0);
            Assert.Null(zOld.Bytes);
            Assert.Null(zNew.Bytes);
            Assert.Equal((v2.Length, v3.Length), ((int)zOld.Size, (int)zNew.Size));
            Assert.Equal("바이너리 파일 (80 B → 96 B)", GitImageDiff.DescribeBinary(zOld, zNew));
        }

        [SkippableFact]
        public async Task RealGit_ReadsBothSides_ForRenameCommitAndBranchCompare()
        {
            Skip.If(GitCommandRunner.FindGit() == null, "git이 설치되어 있지 않음");
            var repo = await InitAsync();
            var v1 = Png(1);
            var v2 = Png(2, 72);
            Write(repo, "a.png", v1);
            await Git(repo, "add", ".");
            await Git(repo, "commit", "-q", "-m", "first");
            var first = (await Git(repo, "rev-parse", "HEAD")).Trim();

            // 최초 커밋: 변경 전 없음
            var (rOld, rNew) = await Read(repo, GitDiffCommands.CommitFile(first, new string[0], "a.png", null));
            Assert.False(rOld.Found);
            Assert.Equal(v1, rNew.Bytes);

            // 이름 변경 스테이지: 변경 전은 원래 경로(HEAD)
            await Git(repo, "mv", "a.png", "b.png");
            var (mOld, mNew) = await Read(repo, GitDiffCommands.Staged("b.png", "a.png"));
            Assert.Equal("a.png", mOld.Path);
            Assert.Equal("b.png", mNew.Path);
            Assert.Equal(v1, mOld.Bytes);
            Assert.Equal(v1, mNew.Bytes);
            Assert.Equal("내용 같음", GitImageDiff.DescribeChange(mOld, mNew));
            await Git(repo, "commit", "-q", "-m", "rename");

            // 브랜치에서 수정 후 커밋: 부모 ↔ 커밋
            await Git(repo, "checkout", "-q", "-b", "topic");
            Write(repo, "b.png", v2);
            await Git(repo, "commit", "-q", "-am", "edit");
            var edit = (await Git(repo, "rev-parse", "HEAD")).Trim();
            var (cOld, cNew) = await Read(repo, GitDiffCommands.CommitFile(edit, await Parents(repo, edit), "b.png", null));
            Assert.Equal(v1, cOld.Bytes);
            Assert.Equal(v2, cNew.Bytes);

            // main에서 다른 파일만 커밋 → main...topic은 merge-base(rename 커밋) ↔ topic
            await Git(repo, "checkout", "-q", "main");
            Write(repo, "other.png", v2);
            await Git(repo, "add", ".");
            await Git(repo, "commit", "-q", "-m", "other");
            var (bOld, bNew) = await Read(repo, GitDiffCommands.RevisionFile("main", "topic", true, "b.png", null));
            Assert.Equal(v1, bOld.Bytes);
            Assert.Equal(v2, bNew.Bytes);
            Assert.Equal(40, bOld.Side.Length);   // merge-base 해시로 풀림

            // 두 끝 비교(main topic): main 쪽에 없는 other.png는 topic에서 "삭제됨"
            var (eOld, eNew) = await Read(repo, GitDiffCommands.RevisionFile("main", "topic", false, "other.png", null));
            Assert.True(eOld.Found);
            Assert.False(eNew.Found);
        }
    }
}
