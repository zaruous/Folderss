using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    public sealed class RecentDocumentsTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "recent-docs-" + Guid.NewGuid().ToString("N"));
        private string Json => Path.Combine(_dir, "recent-documents.json");

        private readonly List<RecentDocuments> _opened = new List<RecentDocuments>();

        private RecentDocuments Open()
        {
            var docs = new RecentDocuments(_dir);
            _opened.Add(docs);
            return docs;
        }

        public void Dispose()
        {
            _opened.ForEach(d => d.Dispose());   // Windows는 잠근 파일이 있으면 폴더를 지우지 못한다
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        /// <summary>프로그램을 다시 켠 것처럼 잠금 없이 새 문서를 만든다. 뒤에 만든 것일수록 최근에 고친 문서.</summary>
        private List<string> SeedDrafts(int count, Func<int, string> content)
        {
            var paths = new List<string>();
            var entries = new List<RecentDocument>();
            Directory.CreateDirectory(Path.Combine(_dir, "drafts"));
            for (var i = 0; i < count; i++)
            {
                var path = Path.Combine(_dir, "drafts", Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(path, content(i));
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(i - count));
                paths.Add(path);
                entries.Add(new RecentDocument { Path = path, Draft = true, Title = "제목 없음 " + (i + 1), Open = true, LastOpened = DateTime.UtcNow });
            }
            File.WriteAllText(Json, JsonSerializer.Serialize(entries));
            return paths;
        }

        [Fact]
        public void CreateDraft_WritesEmptyFileAndNumbersTitles()
        {
            var docs = Open();
            var first = docs.CreateDraft(@"C:\work");
            var second = docs.CreateDraft(@"C:\work");

            Assert.True(docs.IsDraft(first));
            Assert.False(docs.IsDraft(Path.Combine(_dir, "a.txt")));
            Assert.Equal(0, new FileInfo(first).Length);
            Assert.Equal("제목 없음 1", docs.Find(first).Title);
            Assert.Equal("제목 없음 2", docs.Find(second).Title);
            Assert.Equal(@"C:\work", docs.Find(first).Folder);

            docs.RemoveDraft(first);
            Assert.False(File.Exists(first));
            Assert.Equal("제목 없음 1", docs.Find(docs.CreateDraft(null)).Title);
        }

        [Fact]
        public void RemoveDraft_RefusesOtherFiles()
        {
            Directory.CreateDirectory(_dir);
            var path = Path.Combine(_dir, "user.txt");
            File.WriteAllText(path, "내용");

            Assert.Throws<ArgumentException>(() => Open().RemoveDraft(path));
            Assert.True(File.Exists(path));
        }

        [Fact]
        public void BeginRestore_TakesMostRecent_KeepsRestInHistory()
        {
            var paths = SeedDrafts(7, i => "문서 " + i);
            var docs = Open();

            var restored = docs.BeginRestore(5);

            Assert.Equal(paths.AsEnumerable().Reverse().Take(5), restored);
            Assert.All(paths, p => Assert.True(File.Exists(p)));
            var history = docs.History();
            Assert.Equal(7, history.Count);
            Assert.Equal(paths.Take(2).OrderBy(p => p), history.Where(d => !d.Open).Select(d => d.Path).OrderBy(p => p));

            // 넘친 문서도 이력에서 다시 열 수 있다.
            Assert.True(docs.TryOpenDraft(paths[0]));
            Assert.True(docs.Find(paths[0]).Open);
        }

        [Fact]
        public void BeginRestore_DropsEmptyDrafts()
        {
            var paths = SeedDrafts(2, i => i == 0 ? "내용" : string.Empty);
            var restored = Open().BeginRestore(5);

            Assert.Equal(new[] { paths[0] }, restored);
            Assert.False(File.Exists(paths[1]));
        }

        [Fact]
        public void DraftOpenElsewhere_IsNotRestoredOrOpened()
        {
            var path = SeedDrafts(1, i => "내용")[0];
            var first = Open();
            Assert.Single(first.BeginRestore(5));

            var second = Open();
            Assert.Empty(second.BeginRestore(5));
            Assert.False(second.TryOpenDraft(path));
            Assert.True(second.Find(path).Open);   // 첫 창의 상태를 바꾸지 않는다
        }

        [Fact]
        public void BrokenJson_DoesNotLoseDraftContent()
        {
            var path = SeedDrafts(1, i => "소중한 내용")[0];
            File.WriteAllText(Json, "{ 깨진 파일");

            Assert.Equal(new[] { path }, Open().BeginRestore(5));
            Assert.Equal("소중한 내용", File.ReadAllText(path));
        }

        [Fact]
        public void History_ExpiresFilesAfter14Days_ButNotDrafts()
        {
            var draft = SeedDrafts(1, i => "내용")[0];
            var entries = JsonSerializer.Deserialize<List<RecentDocument>>(File.ReadAllText(Json));
            entries[0].LastOpened = DateTime.UtcNow.AddDays(-60);
            entries.Add(new RecentDocument { Path = "old.txt", LastOpened = DateTime.UtcNow.AddDays(-15) });
            entries.Add(new RecentDocument { Path = "recent.txt", LastOpened = DateTime.UtcNow.AddDays(-13) });
            File.WriteAllText(Json, JsonSerializer.Serialize(entries));

            var docs = Open();
            docs.RecordOpen(new string[0]);

            Assert.Equal(new[] { "recent.txt", draft }, docs.History().Select(d => d.Path));
            Assert.True(File.Exists(draft));
        }

        [Fact]
        public void RecordOpen_KeepsAtMost100_AndDoesNotDuplicate()
        {
            Directory.CreateDirectory(_dir);
            var docs = Open();
            docs.RecordOpen(Enumerable.Range(0, 80).Select(i => "a" + i));
            docs.RecordOpen(Enumerable.Range(0, 80).Select(i => "b" + i));
            docs.RecordOpen(new[] { "b0", "B1" });

            var history = docs.History();
            Assert.Equal(RecentDocuments.MaxEntries, history.Count);
            Assert.Equal(80, history.Count(d => d.Path.StartsWith("b")));
            Assert.Equal(new[] { "b0", "b1" }, history.Take(2).Select(d => d.Path).OrderBy(p => p));
        }

        [Fact]
        public void ReadPreview_ReturnsFirstLineCut()
        {
            Directory.CreateDirectory(_dir);
            var path = Path.Combine(_dir, "p.txt");
            File.WriteAllText(path, "\r\n  가나다라마바사\r\n둘째 줄");
            Assert.Equal("가나다…", RecentDocuments.ReadPreview(path, 3));
            Assert.Equal("가나다라마바사", RecentDocuments.ReadPreview(path, 30));
        }
    }
}
