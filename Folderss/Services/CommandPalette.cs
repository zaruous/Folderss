using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Folderss.Services
{
    /// <summary>
    /// 명령 팔레트(Ctrl+Shift+P) 한 항목. 실행은 <see cref="Execute"/> — 기존 메뉴 핸들러를 부르는 람다를 넣는다.
    /// WPF 형식을 쓰지 않아 테스트 프로젝트(net8.0)에서 그대로 쓸 수 있다.
    /// </summary>
    public sealed class PaletteCommand
    {
        /// <summary>최근 사용 기록에 쓰는 고유 ID. 기본 명령은 고정 문자열, 동적 명령은 <c>plugin:</c>·<c>theme:</c>·<c>user:</c> 접두사.</summary>
        public string Id { get; set; }

        /// <summary>목록 앞에 흐리게 보이는 분류(파일·패널·보기·플러그인·사용자 등).</summary>
        public string Category { get; set; }

        public string Title { get; set; }

        /// <summary>검색에만 쓰는 다른 이름(영문·줄임말). 화면에는 보이지 않는다.</summary>
        public string Keywords { get; set; }

        /// <summary>오른쪽에 보이는 단축키 글자(없으면 빈 칸).</summary>
        public string Shortcut { get; set; }

        /// <summary>항목 아래 작은 글씨 설명.</summary>
        public string Description { get; set; }

        public bool IsEnabled { get; set; } = true;

        /// <summary>꺼진 이유(꺼진 항목을 고르면 상태 줄에 보인다).</summary>
        public string DisabledReason { get; set; }

        public Action Execute { get; set; }

        public string DisplayText
        {
            get { return string.IsNullOrEmpty(Category) ? Title : Category + ": " + Title; }
        }
    }

    /// <summary>
    /// 검색어로 명령을 거르고 순서를 정한다.
    /// 검색어를 공백으로 나눈 낱말이 모두 맞아야 남는다(낱말마다 제목 시작 &gt; 제목 단어 시작 &gt; 제목 포함 &gt; 분류·키워드 포함 &gt; 제목 글자 순서 일치).
    /// 점수가 같으면 최근에 쓴 명령, 그다음 원래 순서. 검색어가 없으면 최근 명령을 위로 올린다. 꺼진 명령은 맨 아래.
    /// </summary>
    public enum PaletteMode
    {
        /// <summary>접두사 없음: 명령과 즐겨찾기를 함께(활성 폴더 항목은 빼고).</summary>
        All,
        /// <summary>'*': 즐겨찾기만.</summary>
        Favorites,
        /// <summary>'>': 즐겨찾기를 뺀 명령만.</summary>
        Commands,
        /// <summary>'@': 활성 폴더 패널에 보이는 항목(하위 폴더는 훑지 않음).</summary>
        Files
    }

    public static class CommandPaletteFilter
    {
        public const int TitlePrefixScore = 100;
        public const int WordPrefixScore = 80;
        public const int TitleContainsScore = 60;
        public const int OtherContainsScore = 40;
        public const int SubsequenceScore = 20;
        public const string FavoritesPrefix = "*";
        public const string CommandsPrefix = ">";
        public const string FilesPrefix = "@";
        public const string FavoriteIdPrefix = "favorite:";
        public const string FolderItemIdPrefix = "item:";

        /// <summary>'@'에서 보일 파일 수(최근 수정 순). 폴더는 모두 보인다.</summary>
        public const int MaxFolderItemFiles = 10;

        /// <summary>
        /// '@' 목록에 넣을 항목: 최근에 수정한 파일 <paramref name="maxFiles"/>개(최신 순) 다음에 폴더 전부(원래 순서).
        /// 검색어를 쳐도 이 범위 안에서만 거른다.
        /// </summary>
        public static List<T> SelectFolderItems<T>(IEnumerable<T> items, Func<T, bool> isDirectory, Func<T, DateTime> modifiedAt, int maxFiles)
        {
            var list = (items ?? Enumerable.Empty<T>()).Where(i => i != null).ToList();
            var files = list.Where(i => !isDirectory(i)).OrderByDescending(modifiedAt).Take(Math.Max(0, maxFiles));
            return files.Concat(list.Where(isDirectory)).ToList();
        }

        public static bool IsFolderItem(PaletteCommand command)
        {
            return command.Id != null && command.Id.StartsWith(FolderItemIdPrefix, StringComparison.Ordinal);
        }

        private static bool InMode(PaletteCommand command, PaletteMode mode)
        {
            var isFavorite = command.Id != null && command.Id.StartsWith(FavoriteIdPrefix, StringComparison.Ordinal);
            var isItem = IsFolderItem(command);
            switch (mode)
            {
                case PaletteMode.Favorites: return isFavorite;
                case PaletteMode.Commands: return !isFavorite && !isItem;
                case PaletteMode.Files: return isItem;
                default: return !isItem;
            }
        }

        /// <summary>검색어 맨 앞(앞 공백 무시)의 접두사로 모드를 고르고, 접두사를 뺀 나머지를 <paramref name="rest"/>로 돌려준다.</summary>
        public static PaletteMode ParseMode(string query, out string rest)
        {
            var trimmed = (query ?? string.Empty).TrimStart();
            if (trimmed.StartsWith(FavoritesPrefix, StringComparison.Ordinal))
            {
                rest = trimmed.Substring(FavoritesPrefix.Length);
                return PaletteMode.Favorites;
            }
            if (trimmed.StartsWith(CommandsPrefix, StringComparison.Ordinal))
            {
                rest = trimmed.Substring(CommandsPrefix.Length);
                return PaletteMode.Commands;
            }
            if (trimmed.StartsWith(FilesPrefix, StringComparison.Ordinal))
            {
                rest = trimmed.Substring(FilesPrefix.Length);
                return PaletteMode.Files;
            }
            rest = query ?? string.Empty;
            return PaletteMode.All;
        }

        public static List<PaletteCommand> Filter(
            IEnumerable<PaletteCommand> commands,
            string query,
            IReadOnlyList<string> recentIds)
        {
            if (commands == null)
                return new List<PaletteCommand>();

            // 접두사: '*' 즐겨찾기만, '>' 즐겨찾기를 뺀 명령만, '@' 활성 폴더 항목만. 활성 폴더 항목은 '@'에서만 보인다.
            string rest;
            var mode = ParseMode(query, out rest);

            var tokens = Tokenize(rest);
            var recentRank = new Dictionary<string, int>(StringComparer.Ordinal);
            if (recentIds != null)
            {
                for (var i = 0; i < recentIds.Count; i++)
                {
                    var id = recentIds[i];
                    if (!string.IsNullOrEmpty(id) && !recentRank.ContainsKey(id))
                        recentRank[id] = i;
                }
            }

            var rows = new List<Tuple<PaletteCommand, int, int, int>>();
            var index = 0;
            foreach (var command in commands)
            {
                var order = index++;
                if (command == null)
                    continue;
                if (!InMode(command, mode))
                    continue;
                var score = Score(command, tokens);
                if (score < 0)
                    continue;
                int recent;
                if (command.Id == null || !recentRank.TryGetValue(command.Id, out recent))
                    recent = int.MaxValue;
                rows.Add(Tuple.Create(command, score, recent, order));
            }

            return rows
                .OrderBy(r => r.Item1.IsEnabled ? 0 : 1)
                .ThenByDescending(r => r.Item2)
                .ThenBy(r => r.Item3)
                .ThenBy(r => r.Item4)
                .Select(r => r.Item1)
                .ToList();
        }

        /// <summary>낱말이 하나라도 맞지 않으면 -1. 검색어가 없으면 0.</summary>
        public static int Score(PaletteCommand command, IReadOnlyList<string> tokens)
        {
            var total = 0;
            foreach (var token in tokens)
            {
                var score = ScoreToken(command, token);
                if (score <= 0)
                    return -1;
                total += score;
            }
            return total;
        }

        public static IReadOnlyList<string> Tokenize(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return Array.Empty<string>();
            return query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.ToLowerInvariant())
                .ToList();
        }

        private static int ScoreToken(PaletteCommand command, string token)
        {
            var title = (command.Title ?? string.Empty).ToLowerInvariant();
            if (title.StartsWith(token, StringComparison.Ordinal))
                return TitlePrefixScore;
            if (HasWordStartingWith(title, token))
                return WordPrefixScore;
            if (title.Contains(token))
                return TitleContainsScore;
            var other = ((command.Category ?? string.Empty) + " " + (command.Keywords ?? string.Empty)).ToLowerInvariant();
            if (other.Contains(token))
                return OtherContainsScore;
            if (IsSubsequence(token, title))
                return SubsequenceScore;
            return 0;
        }

        private static bool HasWordStartingWith(string text, string token)
        {
            for (var i = 1; i < text.Length; i++)
            {
                if (IsWordBreak(text[i - 1]) && !IsWordBreak(text[i]) &&
                    string.CompareOrdinal(text, i, token, 0, token.Length) == 0)
                    return true;
            }
            return false;
        }

        private static bool IsWordBreak(char c)
        {
            return char.IsWhiteSpace(c) || c == '(' || c == ')' || c == '-' || c == '/' || c == ':' || c == '.' || c == '·' || c == '_';
        }

        private static bool IsSubsequence(string token, string text)
        {
            var position = 0;
            foreach (var c in token)
            {
                position = text.IndexOf(c, position);
                if (position < 0)
                    return false;
                position++;
            }
            return true;
        }
    }

    /// <summary>
    /// 명령 팔레트 최근 사용 기록(<c>%LOCALAPPDATA%\Folderss\command-history.txt</c>, 한 줄에 명령 ID 하나, 최근 것이 위).
    /// </summary>
    public sealed class CommandHistory
    {
        public const int MaxEntries = 30;

        public static readonly string DefaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Folderss", "command-history.txt");

        private readonly List<string> _ids = new List<string>();

        public IReadOnlyList<string> RecentIds
        {
            get { return _ids; }
        }

        /// <summary>실행한 명령을 맨 위로 올린다(이미 있으면 옮김). 최대 <see cref="MaxEntries"/>개.</summary>
        public void Record(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return;
            _ids.Remove(id);
            _ids.Insert(0, id);
            if (_ids.Count > MaxEntries)
                _ids.RemoveRange(MaxEntries, _ids.Count - MaxEntries);
        }

        /// <summary>파일이 없으면 빈 기록. 읽기 실패는 예외로 올린다(호출하는 쪽이 원인을 남긴다).</summary>
        public static CommandHistory Load(string path)
        {
            var history = new CommandHistory();
            if (!File.Exists(path))
                return history;
            foreach (var line in File.ReadAllLines(path))
            {
                var id = line.Trim();
                if (id.Length > 0 && !history._ids.Contains(id) && history._ids.Count < MaxEntries)
                    history._ids.Add(id);
            }
            return history;
        }

        /// <summary>임시 파일에 쓴 뒤 교체(<see cref="SettingsFile"/>). 실패는 예외.</summary>
        public void Save(string path)
        {
            SettingsFile.WriteAllText(path, string.Join("\n", _ids) + (_ids.Count > 0 ? "\n" : string.Empty));
        }
    }
}
