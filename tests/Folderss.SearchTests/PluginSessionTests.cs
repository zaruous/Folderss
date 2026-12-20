using Folderss.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Folderss.SearchTests
{
    /// <summary>플러그인 종료 감지 기록(plugin-sessions)과 플러그인에 보여 주는 본체 설정 키.</summary>
    public sealed class PluginSessionTests : IDisposable
    {
        private readonly string _root;

        public PluginSessionTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "folderss-plugin-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private static PluginSessionRecord Record(int pid, string reason = null)
        {
            return new PluginSessionRecord
            {
                ProcessId = pid,
                StartedAtUtc = new DateTime(2026, 9, 30, 1, 0, pid % 60, DateTimeKind.Utc),
                Plugins = new List<string> { "sample.hello" },
                ExitReason = reason
            };
        }

        [Fact]
        public void TakeStale_ReturnsAndDeletesDeadRecords_KeepsRunningOnes()
        {
            PluginSessionLog.Write(_root, Record(100, "Environment.Exit"));
            PluginSessionLog.Write(_root, Record(200));
            File.WriteAllText(Path.Combine(_root, "300.json"), "{ broken");

            var stale = PluginSessionLog.TakeStale(_root, r => r.ProcessId == 200);

            var only = Assert.Single(stale);
            Assert.Equal(100, only.ProcessId);
            Assert.Equal("Environment.Exit", only.ExitReason);
            Assert.Equal(new[] { "sample.hello" }, only.Plugins);
            Assert.Equal(new[] { "200.json" }, Directory.GetFiles(_root).Select(Path.GetFileName));
            Assert.Empty(PluginSessionLog.TakeStale(_root, r => r.ProcessId == 200));
        }

        [Fact]
        public void Delete_RemovesOwnRecordOnly()
        {
            PluginSessionLog.Write(_root, Record(1));
            PluginSessionLog.Write(_root, Record(2));

            PluginSessionLog.Delete(_root, 1);
            PluginSessionLog.Delete(_root, 99);

            Assert.Equal(new[] { "2.json" }, Directory.GetFiles(_root).Select(Path.GetFileName));
        }

        [Fact]
        public void TakeStale_MissingDirectory_Empty()
        {
            Assert.Empty(PluginSessionLog.TakeStale(Path.Combine(_root, "none"), r => false));
        }

        [Fact]
        public void Describe_NoReason_SaysForcedTermination()
        {
            var text = PluginSessionLog.Describe(Record(5));
            Assert.Contains("sample.hello", text);
            Assert.Contains("강제 종료", text);
            Assert.Contains("Environment.Exit", PluginSessionLog.Describe(Record(5, "Environment.Exit 호출")));
        }

        [Fact]
        public void AppendLog_Appends()
        {
            var log = Path.Combine(_root, "logs", "plugin-log.txt");
            PluginSessionLog.AppendLog(log, "첫째");
            PluginSessionLog.AppendLog(log, "둘째");

            var content = File.ReadAllText(log);
            Assert.True(content.IndexOf("첫째", StringComparison.Ordinal) < content.IndexOf("둘째", StringComparison.Ordinal));
        }

        [Fact]
        public void AppSettings_ExposesDocumentedKeysOnly()
        {
            var git = new GitSettings { GitExecutablePath = @"C:\git\git.exe", ExcludedFolders = new List<string> { "node_modules", "bin" } };
            var values = PluginAppSettings.Build("Nord", git, new DiffSettings { IgnoreWhitespace = true }, new ConsoleSettings { FontSize = 15 });

            Assert.Equal("Nord", values["theme"]);
            Assert.Equal(@"C:\git\git.exe", values["git.executablePath"]);
            Assert.Equal("node_modules\nbin", values["git.excludedFolders"]);
            Assert.Equal("true", values["diff.ignoreWhitespace"]);
            Assert.Equal("15", values["console.fontSize"]);
            Assert.Equal(new[]
            {
                "console.fontSize", "console.preferredProfileKey",
                "diff.fallbackEncoding", "diff.ignoreWhitespace", "diff.toolArguments", "diff.toolMode", "diff.toolPath", "diff.viewMode",
                "git.baseFolderMode", "git.excludedFolders", "git.executablePath", "git.logAllBranches", "git.logLimit", "git.pullMode", "git.scanDepth",
                "theme"
            }, values.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.DoesNotContain(values.Keys, k => k.StartsWith("plugin", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void AppSettings_HostEnvironmentKeys_Contract11()
        {
            var host = new PluginHostEnvironment
            {
                HostVersion = "1.9.11.0",
                ContractVersion = "1.1.0",
                FontFamily = "Folderss Sans",
                FontFamilyIsCustom = true,
                FontSize = 14.5,
                FontSizeIsCustom = true,
                IsDarkTheme = true,
            };
            var values = PluginAppSettings.Build("Nord", null, null, null, host);

            Assert.Equal(new[]
            {
                "font.family", "font.familyIsCustom", "font.size", "font.sizeIsCustom",
                "host.contractVersion", "host.version", "theme", "theme.isDark"
            }, values.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal("1.9.11.0", values["host.version"]);
            Assert.Equal("1.1.0", values["host.contractVersion"]);
            Assert.Equal("Folderss Sans", values["font.family"]);
            Assert.Equal("true", values["font.familyIsCustom"]);
            Assert.Equal("true", values["font.sizeIsCustom"]);
            Assert.Equal("true", values["theme.isDark"]);
        }

        [Fact]
        public void AppSettings_FontSize_UsesInvariantDecimalPoint()
        {
            var previous = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                // 소수점이 ","인 지역 설정에서도 플러그인이 같은 방식으로 읽을 수 있어야 한다.
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                var values = PluginAppSettings.Build("Black", null, null, null, new PluginHostEnvironment { FontSize = 13.5 });
                Assert.Equal("13.5", values["font.size"]);
                Assert.Equal("false", values["font.familyIsCustom"]);
                Assert.Equal("false", values["theme.isDark"]);
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }

        /// <summary>
        /// 계약 AssemblyVersion은 주 버전(1.0.0.0)에 고정해야 한다. 올리면 새 계약으로 빌드한 플러그인이
        /// 구버전 본체(낮은 AssemblyVersion의 계약 DLL)에서 로드조차 되지 않는다. 추가 변경은 Version(파일 버전)만 올린다.
        /// </summary>
        [Fact]
        public void Contract_AssemblyVersion_StaysOnMajor()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            string csproj = null;
            for (; dir != null && csproj == null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Folderss.PluginContract", "Folderss.PluginContract.csproj");
                if (File.Exists(candidate))
                    csproj = candidate;
            }
            Assert.NotNull(csproj);

            var project = System.Xml.Linq.XDocument.Load(csproj);
            var version = project.Descendants("Version").Single().Value;
            var assemblyVersion = project.Descendants("AssemblyVersion").Single().Value;
            Assert.Equal(Version.Parse(version).Major + ".0.0.0", assemblyVersion);
        }
    }
}
