using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    /// <summary>명령 팔레트(#93): 검색어 거르기·순서, 최근 사용 기록, 사용자 명령 저장 왕복·검사·치환자.</summary>
    public sealed class CommandPaletteTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "folderss-command-palette-" + Guid.NewGuid().ToString("N"));

        public CommandPaletteTests()
        {
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            Directory.Delete(_dir, true);
        }

        private static PaletteCommand Cmd(string id, string category, string title, string keywords = null, bool enabled = true)
        {
            return new PaletteCommand { Id = id, Category = category, Title = title, Keywords = keywords, IsEnabled = enabled };
        }

        private static readonly PaletteCommand[] Sample =
        {
            Cmd("open.file", "열기", "파일 열기…", "open file"),
            Cmd("search.files", "찾기", "파일 찾기", "search find"),
            Cmd("panel.addHome", "패널", "새 패널 추가 (홈 폴더)", "new panel"),
            Cmd("tools.git", "도구", "Git 저장소…", "git repository"),
            Cmd("theme:black", "테마", "블랙 테마", "theme"),
            Cmd("app.settings", "설정", "설정 열기", "settings"),
        };

        private static string[] Ids(IEnumerable<PaletteCommand> commands) => commands.Select(c => c.Id).ToArray();

        [Fact]
        public void StarPrefix_ShowsOnlyFavorites()
        {
            var commands = Sample.Concat(new[]
            {
                Cmd("favorite:D:\\work", "즐겨찾기", "폴더 이동: 작업", "favorite"),
                Cmd("favorite:D:\\docs", "즐겨찾기", "폴더 이동: 문서", "favorite"),
            }).ToArray();

            Assert.Equal(new[] { "favorite:D:\\work", "favorite:D:\\docs" }, Ids(CommandPaletteFilter.Filter(commands, "*", null)));
            Assert.Equal(new[] { "favorite:D:\\docs" }, Ids(CommandPaletteFilter.Filter(commands, "* 문서", null)));
            Assert.Empty(CommandPaletteFilter.Filter(commands, "*git", null));
        }

        [Theory]
        [InlineData("* 문서", PaletteMode.Favorites, " 문서")]
        [InlineData("  *git", PaletteMode.Favorites, "git")]
        [InlineData(">git", PaletteMode.All, ">git")]
        [InlineData("@report", PaletteMode.Files, "report")]
        [InlineData("git >", PaletteMode.All, "git >")]
        [InlineData(null, PaletteMode.All, "")]
        public void ParseMode_ReadsLeadingPrefixOnly(string query, PaletteMode expected, string expectedRest)
        {
            string rest;
            Assert.Equal(expected, CommandPaletteFilter.ParseMode(query, out rest));
            Assert.Equal(expectedRest, rest);
        }

        [Fact]
        public void Prefixes_FilterTheSameList_FolderItemsOnlyUnderAt()
        {
            var commands = Sample.Concat(new[]
            {
                Cmd("favorite:D:\\git", "즐겨찾기", "폴더 이동: git", "favorite"),
                Cmd("item:C:\\src\\.gitignore", "파일", ".gitignore"),
                Cmd("item:C:\\src\\readme.md", "파일", "readme.md"),
            }).ToArray();

            // 접두사 없음: 명령만 — 즐겨찾기·폴더 항목은 빠짐
            Assert.Equal(new[] { "tools.git" }, Ids(CommandPaletteFilter.Filter(commands, "git", null)));
            Assert.Equal(Sample.Length, CommandPaletteFilter.Filter(commands, "", null).Count);
            Assert.Equal(new[] { "favorite:D:\\git" }, Ids(CommandPaletteFilter.Filter(commands, "*git", null)));
            Assert.Equal(new[] { "item:C:\\src\\.gitignore" }, Ids(CommandPaletteFilter.Filter(commands, "@git", null)));
            Assert.Equal(2, CommandPaletteFilter.Filter(commands, "@", null).Count);
            Assert.True(CommandPaletteFilter.IsFolderItem(commands[commands.Length - 1]));
            Assert.False(CommandPaletteFilter.IsFolderItem(commands[0]));
        }

        [Fact]
        public void SelectFolderItems_RecentFilesFirst_CappedAtTen_AllFolders()
        {
            var baseTime = new DateTime(2026, 1, 1);
            // 파일 15개(f0이 가장 오래됨, f14가 최신)와 폴더 3개를 섞어 둔다.
            var items = Enumerable.Range(0, 15).Select(i => (Name: "f" + i, Dir: false, Mod: baseTime.AddDays(i)))
                .Concat(new[] { (Name: "d0", Dir: true, Mod: baseTime), (Name: "d1", Dir: true, Mod: baseTime.AddDays(99)), (Name: "d2", Dir: true, Mod: baseTime) })
                .OrderBy(x => x.Name.GetHashCode())
                .ToList();

            var picked = CommandPaletteFilter.SelectFolderItems(items, x => x.Dir, x => x.Mod, CommandPaletteFilter.MaxFolderItemFiles)
                .Select(x => x.Name).ToArray();

            Assert.Equal(new[] { "f14", "f13", "f12", "f11", "f10", "f9", "f8", "f7", "f6", "f5" }, picked.Take(10).ToArray());
            Assert.Equal(new[] { "d0", "d1", "d2" }, picked.Skip(10).OrderBy(n => n).ToArray());
            Assert.Equal(13, picked.Length);
        }

        [Fact]
        public void EmptyQuery_KeepsOrder_RecentFirst()
        {
            var result = CommandPaletteFilter.Filter(Sample, "", new[] { "app.settings", "tools.git" });
            Assert.Equal(new[] { "app.settings", "tools.git", "open.file", "search.files", "panel.addHome", "theme:black" }, Ids(result));
        }

        [Fact]
        public void TitlePrefix_BeatsContains()
        {
            // "파일 열기"는 제목 시작, "파일 찾기"도 제목 시작 → 원래 순서. "새 패널 추가"는 '파일'이 없으니 빠진다.
            var result = CommandPaletteFilter.Filter(Sample, "파일", null);
            Assert.Equal(new[] { "open.file", "search.files" }, Ids(result));

            // '열기'는 "설정 열기"(단어 시작)와 "파일 열기"(단어 시작), 분류 "열기"는 더 낮다 → 둘 다 같은 점수, 원래 순서
            var open = CommandPaletteFilter.Filter(Sample, "열기", null);
            Assert.Equal(new[] { "open.file", "app.settings" }, Ids(open));
        }

        [Fact]
        public void AllTokensMustMatch()
        {
            Assert.Equal(new[] { "search.files" }, Ids(CommandPaletteFilter.Filter(Sample, "파일 찾", null)));
            Assert.Empty(CommandPaletteFilter.Filter(Sample, "파일 없는말", null));
        }

        [Fact]
        public void KeywordsAndCategory_Match_CaseInsensitive()
        {
            Assert.Equal(new[] { "tools.git" }, Ids(CommandPaletteFilter.Filter(Sample, "GIT", null)));
            Assert.Equal(new[] { "theme:black" }, Ids(CommandPaletteFilter.Filter(Sample, "theme", null)));
            // 분류 "패널"로도 찾는다(제목에도 '패널'이 있으니 제목 점수)
            Assert.Contains("panel.addHome", Ids(CommandPaletteFilter.Filter(Sample, "패널", null)));
        }

        [Fact]
        public void Subsequence_MatchesLast()
        {
            // "설열" → "설정 열기" 글자 순서 일치
            Assert.Equal(new[] { "app.settings" }, Ids(CommandPaletteFilter.Filter(Sample, "설열", null)));
        }

        [Fact]
        public void HigherScoreWins_OverRecent()
        {
            var commands = new[]
            {
                Cmd("a", "보기", "콘솔 열기"),
                Cmd("b", "도구", "새 콘솔"),
            };
            // "콘솔": a는 제목 시작(100), b는 단어 시작(80). b가 최근이어도 점수가 먼저.
            Assert.Equal(new[] { "a", "b" }, Ids(CommandPaletteFilter.Filter(commands, "콘솔", new[] { "b" })));
            // 점수가 같으면 최근이 위
            var same = new[] { Cmd("x", "", "열기 하나"), Cmd("y", "", "열기 둘") };
            Assert.Equal(new[] { "y", "x" }, Ids(CommandPaletteFilter.Filter(same, "열기", new[] { "y" })));
        }

        [Fact]
        public void DisabledCommands_GoLast()
        {
            var commands = new[]
            {
                Cmd("off", "", "파일 찾기", enabled: false),
                Cmd("on", "", "파일 열기"),
            };
            Assert.Equal(new[] { "on", "off" }, Ids(CommandPaletteFilter.Filter(commands, "", new[] { "off" })));
        }

        [Fact]
        public void History_RecordMovesToFront_Caps_AndRoundTrips()
        {
            var history = new CommandHistory();
            for (var i = 0; i < CommandHistory.MaxEntries + 5; i++)
                history.Record("c" + i);
            history.Record("c10");
            Assert.Equal(CommandHistory.MaxEntries, history.RecentIds.Count);
            Assert.Equal("c10", history.RecentIds[0]);
            Assert.Equal(1, history.RecentIds.Count(id => id == "c10"));

            var path = Path.Combine(_dir, "command-history.txt");
            history.Save(path);
            var loaded = CommandHistory.Load(path);
            Assert.Equal(history.RecentIds, loaded.RecentIds);

            Assert.Empty(CommandHistory.Load(Path.Combine(_dir, "none.txt")).RecentIds);
        }

        [Fact]
        public void UserCommands_SaveThenLoad_RoundTrips()
        {
            var path = Path.Combine(_dir, "user-commands.json");
            var commands = new List<UserCommand>
            {
                new UserCommand { Name = "VS Code로 열기", Kind = UserCommand.KindRun, Target = @"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe", Arguments = "\"{path}\"" },
                new UserCommand { Name = "작업 폴더", Kind = UserCommand.KindOpen, Target = @"D:\작업 폴더" },
            };
            UserCommandStore.Save(commands, path);

            string error;
            var loaded = UserCommandStore.Load(path, out error);
            Assert.Null(error);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(commands[0].Id, loaded[0].Id);
            Assert.Equal("VS Code로 열기", loaded[0].Name);
            Assert.Equal(UserCommand.KindRun, loaded[0].Kind);
            Assert.Equal(commands[0].Target, loaded[0].Target);
            Assert.Equal("\"{path}\"", loaded[0].Arguments);
            Assert.Equal(UserCommand.KindOpen, loaded[1].Kind);
            Assert.Equal(@"D:\작업 폴더", loaded[1].Target);
            // 한글은 이스케이프하지 않고 그대로 쓴다(사람이 직접 고칠 수 있게)
            Assert.Contains("작업 폴더", File.ReadAllText(path));
        }

        [Fact]
        public void UserCommands_Load_MissingIsEmpty_BrokenReportsError()
        {
            string error;
            Assert.Empty(UserCommandStore.Load(Path.Combine(_dir, "none.json"), out error));
            Assert.Null(error);

            var broken = Path.Combine(_dir, "broken.json");
            File.WriteAllText(broken, "{ \"commands\": [");
            Assert.Empty(UserCommandStore.Load(broken, out error));
            Assert.NotNull(error);
        }

        [Fact]
        public void UserCommands_Normalize_DropsBlank_FixesKindAndDuplicateIds()
        {
            var path = Path.Combine(_dir, "normalize.json");
            File.WriteAllText(path,
                "{\"commands\":[" +
                "{\"id\":\"same\",\"name\":\" 하나 \",\"kind\":\"OPEN\",\"target\":\" C:\\\\a \"}," +
                "{\"id\":\"same\",\"name\":\"둘\",\"kind\":\"weird\",\"target\":\"b.exe\"}," +
                "{\"name\":\"\",\"target\":\"x\"}," +
                "{\"name\":\"대상 없음\",\"target\":\"\"}]}");
            string error;
            var loaded = UserCommandStore.Load(path, out error);
            Assert.Null(error);
            Assert.Equal(2, loaded.Count);
            Assert.Equal("하나", loaded[0].Name);
            Assert.Equal(UserCommand.KindOpen, loaded[0].Kind);
            Assert.Equal(@"C:\a", loaded[0].Target);
            Assert.Equal(UserCommand.KindRun, loaded[1].Kind);
            Assert.NotEqual(loaded[0].Id, loaded[1].Id);
        }

        [Fact]
        public void UserCommands_Validate()
        {
            Assert.NotNull(UserCommandStore.Validate(new UserCommand { Name = "", Target = "a" }));
            Assert.NotNull(UserCommandStore.Validate(new UserCommand { Name = "a", Target = " " }));
            Assert.NotNull(UserCommandStore.Validate(new UserCommand { Name = "a", Target = "b", Kind = "other" }));
            Assert.Null(UserCommandStore.Validate(new UserCommand { Name = "a", Target = "b", Kind = UserCommand.KindOpen }));
        }

        private static readonly UserCommandContext Context = new UserCommandContext
        {
            CurrentFolder = @"C:\work",
            OtherFolder = @"D:\backup",
            SelectedPaths = new[] { @"C:\work\a b.txt", @"C:\work\c.txt" }
        };

        [Theory]
        [InlineData("\"{path}\"", "\"C:\\work\"")]
        [InlineData("{other}", "D:\\backup")]
        [InlineData("--file \"{file}\"", "--file \"C:\\work\\a b.txt\"")]
        [InlineData("{NAME}", "a b.txt")]
        [InlineData("{files}", "\"C:\\work\\a b.txt\" \"C:\\work\\c.txt\"")]
        [InlineData("{unknown} {", "{unknown} {")]
        [InlineData("", "")]
        public void Expander_ReplacesPlaceholders(string template, string expected)
        {
            string error;
            Assert.Equal(expected, UserCommandExpander.Expand(template, Context, out error));
            Assert.Null(error);
        }

        [Fact]
        public void Expander_MissingSelectionOrFolder_ReportsError()
        {
            var empty = new UserCommandContext { CurrentFolder = @"C:\work" };
            string error;
            Assert.Null(UserCommandExpander.Expand("\"{file}\"", empty, out error));
            Assert.NotNull(error);
            Assert.Null(UserCommandExpander.Expand("{other}", empty, out error));
            Assert.NotNull(error);
            Assert.Equal(@"C:\work", UserCommandExpander.Expand("{path}", empty, out error));
            Assert.Null(error);
        }

        [Fact]
        public void Expander_ExpandsEnvironmentBeforePlaceholders()
        {
            Environment.SetEnvironmentVariable("FOLDERSS_TEST_TOOL", @"C:\tools");
            var context = new UserCommandContext { CurrentFolder = @"C:\100%FOLDERSS_TEST_TOOL%" };
            string error;
            // 환경 변수는 템플릿에서만 펼치고, 치환자로 들어온 폴더 이름 속 %…%는 그대로 둔다.
            Assert.Equal(@"C:\tools\run.exe C:\100%FOLDERSS_TEST_TOOL%",
                UserCommandExpander.Expand(@"%FOLDERSS_TEST_TOOL%\run.exe {path}", context, out error));
            Assert.Null(error);
        }
    }
}
