using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace Folderss.Services
{
    /// <summary>recent-documents.json의 한 항목. 저장 안 한 새 문서(<see cref="Draft"/>) 또는 뷰어 탭으로 연 파일.</summary>
    public sealed class RecentDocument
    {
        /// <summary>파일 경로. 새 문서면 보관본(drafts\ID.txt) 경로.</summary>
        public string Path { get; set; }
        public bool Draft { get; set; }

        /// <summary>새 문서의 탭 제목("제목 없음 1").</summary>
        public string Title { get; set; }

        /// <summary>새 문서를 만든 폴더. 저장 창의 시작 위치.</summary>
        public string Folder { get; set; }

        /// <summary>새 문서가 탭으로 열려 있는지. 다음 시작 때 다시 열 후보다.</summary>
        public bool Open { get; set; }

        /// <summary>마지막으로 열려 있던 시각(UTC).</summary>
        public DateTime LastOpened { get; set; }
    }

    /// <summary>
    /// 저장하지 않은 새 문서의 보관본과 최근 조회 이력(docs/items/new-file-drafts.md).
    /// <list type="bullet">
    /// <item>보관본: <c>%LOCALAPPDATA%\Folderss\drafts\&lt;랜덤 ID&gt;.txt</c>. %TEMP%는 Windows 저장소 센스 등이 지울 수 있어 쓰지 않는다.</item>
    /// <item>메타데이터: <c>%LOCALAPPDATA%\Folderss\recent-documents.json</c>. 여러 Folderss가 함께 써도 되게 매번 읽고 고쳐 쓴다.</item>
    /// <item>내용이 있는 보관본은 유일한 사본이므로 기간·개수 제한으로 지우지 않는다.</item>
    /// </list>
    /// 쓰기 실패는 예외로 알린다.
    /// </summary>
    public sealed class RecentDocuments : IDisposable
    {
        public const int MaxEntries = 100;
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static readonly RecentDocuments Shared = new RecentDocuments(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folderss"));

        private readonly string _draftDirectory;
        private readonly string _jsonPath;
        private readonly Dictionary<string, FileStream> _locks = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);

        public RecentDocuments(string directory)
        {
            _draftDirectory = Path.Combine(directory, "drafts");
            _jsonPath = Path.Combine(directory, "recent-documents.json");
        }

        public bool IsDraft(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                string.Equals(Path.GetDirectoryName(path), _draftDirectory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>빈 새 문서를 만들고 보관본 경로를 돌려준다.</summary>
        public string CreateDraft(string folder)
        {
            return Update(list =>
            {
                Directory.CreateDirectory(_draftDirectory);
                var path = Path.Combine(_draftDirectory, Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(path, string.Empty);
                TryAcquire(path);

                var number = 1;
                while (list.Any(d => d.Draft && d.Title == "제목 없음 " + number))
                    number++;
                list.Add(new RecentDocument
                {
                    Path = path,
                    Draft = true,
                    Title = "제목 없음 " + number,
                    Folder = folder,
                    Open = true,
                    LastOpened = DateTime.UtcNow,
                });
                return path;
            });
        }

        public RecentDocument Find(string path)
        {
            return Read().FirstOrDefault(d => SamePath(d.Path, path));
        }

        /// <summary>새 문서의 탭 제목. 이력을 읽지 못해도 문서는 열 수 있게 기본 제목을 돌려준다.</summary>
        public string GetTitle(string path)
        {
            try
            {
                return Find(path)?.Title ?? "제목 없음";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("recent-documents.json 읽기 실패: " + ex);
                return "제목 없음";
            }
        }

        /// <summary>이력에서 고른 새 문서를 다시 탭으로 열 때 부른다. 다른 Folderss가 열고 있으면 false.</summary>
        public bool TryOpenDraft(string path)
        {
            if (!TryAcquire(path))
                return false;
            Update(list =>
            {
                var draft = list.FirstOrDefault(d => SamePath(d.Path, path));
                if (draft != null)
                {
                    draft.Open = true;
                    draft.LastOpened = DateTime.UtcNow;
                }
                return true;
            });
            return true;
        }

        /// <summary>보관본과 항목을 지운다(다른 곳에 저장했거나 사용자가 버린 문서).</summary>
        public void RemoveDraft(string path)
        {
            if (!IsDraft(path))
                throw new ArgumentException("Not a draft path.", nameof(path));
            Update(list =>
            {
                File.Delete(path);
                Release(path);
                return list.RemoveAll(d => SamePath(d.Path, path));
            });
        }

        /// <summary>
        /// 시작할 때 다시 열 새 문서를 고른다: 지난번에 열려 있던 것 중 최근에 고친 순으로 <paramref name="max"/>개.
        /// 나머지는 이력에만 남기고, 빈 문서는 지운다.
        /// </summary>
        public List<string> BeginRestore(int max)
        {
            return Update(list =>
            {
                var chosen = new List<string>();
                foreach (var draft in list.Where(d => d.Draft && d.Open)
                    .OrderByDescending(d => File.GetLastWriteTimeUtc(d.Path)).ToList())
                {
                    if (!TryAcquire(draft.Path))
                        continue;   // 다른 Folderss가 열고 있다
                    if (new FileInfo(draft.Path).Length == 0)
                    {
                        File.Delete(draft.Path);
                        Release(draft.Path);
                        list.Remove(draft);
                    }
                    else if (chosen.Count < max)
                    {
                        chosen.Add(draft.Path);
                    }
                    else
                    {
                        draft.Open = false;
                        Release(draft.Path);
                    }
                }
                Prune(list);
                return chosen;
            });
        }

        /// <summary>종료·숨기기 시점에 열려 있던 문서를 이력에 남긴다.</summary>
        public void RecordOpen(IEnumerable<string> paths)
        {
            Update(list =>
            {
                var now = DateTime.UtcNow;
                foreach (var path in paths)
                {
                    var entry = list.FirstOrDefault(d => SamePath(d.Path, path));
                    if (entry == null)
                    {
                        if (IsDraft(path))
                            continue;
                        list.Add(entry = new RecentDocument { Path = path });
                    }
                    entry.LastOpened = now;
                }
                Prune(list);
                return true;
            });
        }

        /// <summary>최근 순 이력.</summary>
        public List<RecentDocument> History()
        {
            var list = Read();
            Prune(list);
            return list.OrderByDescending(d => d.LastOpened).ToList();
        }

        /// <summary>새 문서의 첫 글줄(이력 메뉴에서 "제목 없음 n"끼리 구별하는 용도). 읽지 못하면 빈 문자열.</summary>
        public static string ReadPreview(string path, int maxLength)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var buffer = new char[1024];
                    var text = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)).Trim();
                    var line = text.Split('\r', '\n')[0].Replace('\t', ' ');
                    return line.Length > maxLength ? line.Substring(0, maxLength) + "…" : line;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        /// <summary>일반 파일만 기간(14일)·개수(전체 100개)로 줄인다. 새 문서는 유일한 사본이라 남긴다.</summary>
        private static void Prune(List<RecentDocument> list)
        {
            var oldest = DateTime.UtcNow - KeepFor;
            list.RemoveAll(d => !d.Draft && d.LastOpened < oldest);
            var room = Math.Max(0, MaxEntries - list.Count(d => d.Draft));
            foreach (var extra in list.Where(d => !d.Draft).OrderByDescending(d => d.LastOpened).Skip(room).ToList())
                list.Remove(extra);
        }

        // ── 같은 새 문서를 두 Folderss가 함께 고쳐 서로 덮어쓰지 않게 하는 잠금 ──

        private bool TryAcquire(string path)
        {
            if (_locks.ContainsKey(path))
                return true;
            try
            {
                _locks[path] = new FileStream(Path.ChangeExtension(path, ".lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void Release(string path)
        {
            if (_locks.Remove(path, out var stream))
                stream.Dispose();
        }

        /// <summary>잡고 있는 문서 잠금을 모두 푼다. <see cref="Shared"/>는 프로세스가 끝날 때 저절로 풀린다.</summary>
        public void Dispose()
        {
            foreach (var path in _locks.Keys.ToList())
                Release(path);
        }

        // ── 파일 ──

        private List<RecentDocument> Read()
        {
            return Locked(Load);
        }

        private T Update<T>(Func<List<RecentDocument>, T> change)
        {
            return Locked(() =>
            {
                var list = Load();
                var result = change(list);
                SettingsFile.WriteAllText(_jsonPath, JsonSerializer.Serialize(list, JsonOptions));
                return result;
            });
        }

        private static T Locked<T>(Func<T> action)
        {
            using (var mutex = new Mutex(false, @"Local\Folderss.RecentDocuments"))
            {
                try { mutex.WaitOne(); }
                catch (AbandonedMutexException) { }   // 쓰던 프로세스가 죽었다. 파일은 교체 방식이라 깨지지 않는다.
                try { return action(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private List<RecentDocument> Load()
        {
            var list = new List<RecentDocument>();
            if (File.Exists(_jsonPath))
            {
                try
                {
                    list = JsonSerializer.Deserialize<List<RecentDocument>>(File.ReadAllText(_jsonPath)) ?? list;
                }
                catch (JsonException ex)
                {
                    Trace.WriteLine("recent-documents.json 읽기 실패: " + ex);
                }
            }
            list.RemoveAll(d => d == null || string.IsNullOrEmpty(d.Path) || (d.Draft && !(IsDraft(d.Path) && File.Exists(d.Path))));

            // JSON이 깨졌거나 기록 전에 종료돼 목록에 없는 보관본도 잃어버리지 않게 다시 넣는다.
            if (Directory.Exists(_draftDirectory))
            {
                foreach (var path in Directory.GetFiles(_draftDirectory, "*.txt").Where(p => !list.Any(d => SamePath(d.Path, p))))
                    list.Add(new RecentDocument
                    {
                        Path = path,
                        Draft = true,
                        Title = "복구된 문서",
                        Open = true,
                        LastOpened = File.GetLastWriteTimeUtc(path),
                    });
            }
            return list;
        }

        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
