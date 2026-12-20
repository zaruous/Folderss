using System.Collections.Generic;
using System.Globalization;

namespace Folderss.Services
{
    /// <summary>
    /// 플러그인에 알려 주는 본체 환경(계약 1.1~). <see cref="PluginAppSettings.Build"/>가 <c>host.*</c>·<c>font.*</c>·<c>theme.isDark</c> 키로 바꾼다.
    /// WPF·설정 서비스에 묶이지 않게 값만 담는다(테스트 프로젝트가 이 파일을 그대로 링크한다).
    /// </summary>
    public sealed class PluginHostEnvironment
    {
        public string HostVersion { get; set; }
        public string ContractVersion { get; set; }

        /// <summary>실제로 적용된 글꼴 이름(사용자가 고른 것, 없으면 테마 글꼴).</summary>
        public string FontFamily { get; set; }
        public bool FontFamilyIsCustom { get; set; }

        /// <summary>실제로 적용된 기본 글자 크기(사용자 값, 없으면 본체 기본).</summary>
        public double FontSize { get; set; }
        public bool FontSizeIsCustom { get; set; }

        public bool IsDarkTheme { get; set; }
    }

    /// <summary>
    /// 플러그인에 읽기 전용으로 보여 주는 본체 설정. 키는 플러그인과의 약속이므로 C# 속성 이름에 묶지 않고 여기서 명시한다
    /// (리플렉션으로 자동 노출하면 속성 이름 변경이 플러그인을 조용히 깨뜨리고, 나중에 추가한 민감한 값도 그대로 새어 나간다).
    /// 다른 플러그인의 설정(plugin-data)은 넣지 않는다. 목록 값은 줄바꿈(\n)으로 잇는다.
    /// 키를 추가하면 계약 <c>GetAppSettings</c> 주석, <c>docs/plugin-development.md</c> 키 표(추가 버전), <c>PluginSessionTests</c>를 함께 고친다.
    /// </summary>
    public static class PluginAppSettings
    {
        public static Dictionary<string, string> Build(string theme, GitSettings git, DiffSettings diff, ConsoleSettings console,
            PluginHostEnvironment host = null)
        {
            var values = new Dictionary<string, string>
            {
                ["theme"] = theme
            };
            if (git != null)
            {
                values["git.executablePath"] = git.GitExecutablePath;
                values["git.baseFolderMode"] = git.BaseFolderMode.ToString();
                values["git.pullMode"] = git.PullMode.ToString();
                values["git.scanDepth"] = git.ScanDepth.ToString();
                values["git.excludedFolders"] = string.Join("\n", git.ExcludedFolders ?? new List<string>());
                values["git.logLimit"] = git.LogLimit.ToString();
                values["git.logAllBranches"] = git.LogAllBranches ? "true" : "false";
            }
            if (diff != null)
            {
                values["diff.ignoreWhitespace"] = diff.IgnoreWhitespace ? "true" : "false";
                values["diff.fallbackEncoding"] = diff.FallbackEncoding.ToString();
                values["diff.viewMode"] = diff.DiffViewMode.ToString();
                values["diff.toolMode"] = diff.DiffToolMode.ToString();
                values["diff.toolPath"] = diff.DiffToolPath;
                values["diff.toolArguments"] = diff.DiffToolArguments;
            }
            if (console != null)
            {
                values["console.preferredProfileKey"] = console.PreferredProfileKey;
                values["console.fontSize"] = console.FontSize.ToString();
            }
            if (host != null)
            {
                // 계약 1.1. 숫자는 지역 설정과 무관하게 "." 소수점.
                values["host.version"] = host.HostVersion;
                values["host.contractVersion"] = host.ContractVersion;
                values["font.family"] = host.FontFamily;
                values["font.familyIsCustom"] = host.FontFamilyIsCustom ? "true" : "false";
                values["font.size"] = host.FontSize.ToString(CultureInfo.InvariantCulture);
                values["font.sizeIsCustom"] = host.FontSizeIsCustom ? "true" : "false";
                values["theme.isDark"] = host.IsDarkTheme ? "true" : "false";
            }
            return values;
        }
    }
}
