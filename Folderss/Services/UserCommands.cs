using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Folderss.Services
{
    /// <summary>
    /// 사용자가 명령 팔레트에 추가한 명령(설정 &gt; 명령 팔레트).
    /// <see cref="Kind"/>가 <c>run</c>이면 <see cref="Target"/> 프로그램을 <see cref="Arguments"/>로 실행, <c>open</c>이면 <see cref="Target"/> 경로를 연다.
    /// 대상·인수·작업 폴더에는 <see cref="UserCommandExpander"/>의 치환자(<c>{path}</c> 등)와 환경 변수(<c>%USERPROFILE%</c>)를 쓸 수 있다.
    /// </summary>
    public sealed class UserCommand
    {
        public const string KindRun = "run";
        public const string KindOpen = "open";

        [JsonPropertyName("id")]
        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("kind")]
        public string Kind { get; set; } = KindRun;

        /// <summary>실행할 프로그램(run) 또는 열 파일·폴더 경로(open).</summary>
        [JsonPropertyName("target")]
        public string Target { get; set; } = string.Empty;

        /// <summary>run 전용 인수.</summary>
        [JsonPropertyName("arguments")]
        public string Arguments { get; set; } = string.Empty;

        /// <summary>run 전용 작업 폴더. 비우면 활성 패널의 현재 폴더.</summary>
        [JsonPropertyName("workingDirectory")]
        public string WorkingDirectory { get; set; } = string.Empty;

        [JsonIgnore]
        public string KindDisplayName
        {
            get { return string.Equals(Kind, KindOpen, StringComparison.OrdinalIgnoreCase) ? "경로 열기" : "프로그램 실행"; }
        }

        public UserCommand Clone()
        {
            return (UserCommand)MemberwiseClone();
        }
    }

    /// <summary>사용자 명령 목록을 <c>%LOCALAPPDATA%\Folderss\user-commands.json</c>에 저장한다.</summary>
    public static class UserCommandStore
    {
        public const string FileName = "user-commands.json";

        public static readonly string DefaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Folderss", FileName);

        private sealed class FileModel
        {
            [JsonPropertyName("version")]
            public int Version { get; set; } = 1;

            [JsonPropertyName("commands")]
            public List<UserCommand> Commands { get; set; } = new List<UserCommand>();
        }

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>
        /// 파일이 없으면 빈 목록. 읽지 못하면 빈 목록과 <paramref name="error"/>(원인) — 깨진 파일을 덮어쓰지 않도록 호출하는 쪽이 저장을 막을 수 있다.
        /// 이름·대상이 빈 항목은 버린다.
        /// </summary>
        public static List<UserCommand> Load(string path, out string error)
        {
            error = null;
            if (!File.Exists(path))
                return new List<UserCommand>();
            try
            {
                var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path, Encoding.UTF8), Options);
                return Normalize(model == null ? null : model.Commands);
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                error = ex.Message;
                return new List<UserCommand>();
            }
        }

        /// <summary>임시 파일에 쓴 뒤 교체(<see cref="SettingsFile"/>). 실패는 예외로 알린다.</summary>
        public static void Save(IEnumerable<UserCommand> commands, string path)
        {
            var model = new FileModel { Commands = Normalize(commands) };
            SettingsFile.WriteAllText(path, JsonSerializer.Serialize(model, Options));
        }

        /// <summary>설정 창 입력 검사. 오류 문구 또는 null.</summary>
        public static string Validate(UserCommand command)
        {
            if (command == null)
                return "명령이 없습니다.";
            if (string.IsNullOrWhiteSpace(command.Name))
                return "이름을 입력하세요.";
            if (string.IsNullOrWhiteSpace(command.Target))
                return string.Equals(command.Kind, UserCommand.KindOpen, StringComparison.OrdinalIgnoreCase)
                    ? "열 경로를 입력하세요."
                    : "실행할 프로그램을 입력하세요.";
            if (!string.Equals(command.Kind, UserCommand.KindRun, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(command.Kind, UserCommand.KindOpen, StringComparison.OrdinalIgnoreCase))
                return "알 수 없는 종류입니다: " + command.Kind;
            return null;
        }

        private static List<UserCommand> Normalize(IEnumerable<UserCommand> commands)
        {
            var result = new List<UserCommand>();
            if (commands == null)
                return result;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in commands)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.Name) || string.IsNullOrWhiteSpace(source.Target))
                    continue;
                var command = source.Clone();
                command.Name = command.Name.Trim();
                command.Target = command.Target.Trim();
                command.Arguments = command.Arguments ?? string.Empty;
                command.WorkingDirectory = (command.WorkingDirectory ?? string.Empty).Trim();
                command.Kind = string.Equals(command.Kind, UserCommand.KindOpen, StringComparison.OrdinalIgnoreCase)
                    ? UserCommand.KindOpen
                    : UserCommand.KindRun;
                if (string.IsNullOrWhiteSpace(command.Id) || !ids.Add(command.Id))
                {
                    command.Id = Guid.NewGuid().ToString("N");
                    ids.Add(command.Id);
                }
                result.Add(command);
            }
            return result;
        }
    }

    /// <summary>사용자 명령을 실행할 때의 화면 상태(활성 폴더 패널 기준).</summary>
    public sealed class UserCommandContext
    {
        /// <summary>활성 패널의 실제 폴더(zip 안이면 zip이 있는 폴더).</summary>
        public string CurrentFolder { get; set; }

        /// <summary>반대편 패널의 실제 폴더.</summary>
        public string OtherFolder { get; set; }

        /// <summary>활성 패널에서 선택한 실제 파일·폴더 경로(목록 순서). zip 안 항목은 넣지 않는다.</summary>
        public IReadOnlyList<string> SelectedPaths { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// 사용자 명령 치환자를 채운다. 환경 변수(<c>%NAME%</c>)를 먼저 펼친 뒤 치환자를 바꾼다(파일 이름 속 <c>%</c>가 펼쳐지지 않게).
    /// <list type="bullet">
    /// <item><c>{path}</c> 활성 패널 현재 폴더, <c>{other}</c> 반대편 패널 현재 폴더</item>
    /// <item><c>{file}</c> 첫 선택 항목 전체 경로, <c>{name}</c> 그 이름</item>
    /// <item><c>{files}</c> 선택 항목 모두를 큰따옴표로 감싸 공백으로 이은 것</item>
    /// </list>
    /// <c>{files}</c>를 뺀 값은 따옴표 없이 들어가므로 공백이 있을 수 있는 곳은 <c>"{file}"</c>처럼 직접 감싼다. 모르는 <c>{…}</c>는 그대로 둔다.
    /// </summary>
    public static class UserCommandExpander
    {
        public static readonly IReadOnlyList<string> Placeholders = new[] { "{path}", "{other}", "{file}", "{name}", "{files}" };

        /// <summary>치환 결과. 필요한 값(선택 항목 등)이 없으면 null과 <paramref name="error"/>.</summary>
        public static string Expand(string template, UserCommandContext context, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(template))
                return string.Empty;
            context = context ?? new UserCommandContext();
            var selected = context.SelectedPaths ?? Array.Empty<string>();

            var text = Environment.ExpandEnvironmentVariables(template);
            var builder = new StringBuilder(text.Length);
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == '{')
                {
                    var end = text.IndexOf('}', i + 1);
                    if (end > i)
                    {
                        var name = text.Substring(i + 1, end - i - 1).ToLowerInvariant();
                        string value;
                        if (TryResolve(name, context, selected, out value, out error))
                        {
                            if (error != null)
                                return null;
                            builder.Append(value);
                            i = end + 1;
                            continue;
                        }
                    }
                }
                builder.Append(text[i]);
                i++;
            }
            return builder.ToString();
        }

        /// <summary>알려진 치환자면 true. 값이 없으면 true와 <paramref name="error"/>.</summary>
        private static bool TryResolve(string name, UserCommandContext context, IReadOnlyList<string> selected, out string value, out string error)
        {
            value = null;
            error = null;
            switch (name)
            {
                case "path":
                    value = context.CurrentFolder;
                    if (string.IsNullOrEmpty(value))
                        error = "활성 폴더 패널의 현재 폴더가 없습니다.";
                    return true;
                case "other":
                    value = context.OtherFolder;
                    if (string.IsNullOrEmpty(value))
                        error = "반대편 폴더 패널이 없습니다.";
                    return true;
                case "file":
                case "name":
                    if (selected.Count == 0)
                    {
                        error = "활성 패널에서 파일이나 폴더를 선택하세요.";
                        return true;
                    }
                    value = name == "file" ? selected[0] : Path.GetFileName(selected[0].TrimEnd('\\', '/'));
                    return true;
                case "files":
                    if (selected.Count == 0)
                    {
                        error = "활성 패널에서 파일이나 폴더를 선택하세요.";
                        return true;
                    }
                    value = string.Join(" ", selected.Select(p => "\"" + p + "\""));
                    return true;
                default:
                    return false;
            }
        }
    }
}
