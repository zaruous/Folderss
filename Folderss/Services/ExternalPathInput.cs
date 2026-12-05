using System;
using System.Collections.Generic;
using System.IO;

namespace Folderss.Services
{
    /// <summary>폴더 패널 밖에서 들어온 경로(경로 열기 입력·클립보드·끌어다 놓기)를 정리하고 파일/폴더로 나눈다.</summary>
    public static class ExternalPathInput
    {
        public enum Kind { None, File, Folder }

        /// <summary>
        /// 입력 문자열을 절대 경로로 정리한다. 탐색기 "경로로 복사"의 큰따옴표, 앞뒤 공백, 환경 변수(%USERPROFILE%),
        /// file:/// URI를 처리한다. 경로로 볼 수 없으면 null.
        /// </summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var value = FirstNonEmptyLine(text).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2).Trim();
            if (value.Length == 0)
                return null;

            if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !uri.IsFile)
                    return null;
                value = uri.LocalPath;
            }

            value = Environment.ExpandEnvironmentVariables(value);
            if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(value))
                return null;

            try
            {
                var full = Path.GetFullPath(value);
                // 루트(C:\)가 아니면 끝 구분자를 떼어 탭 제목·중복 탭 찾기가 같은 경로로 보게 한다.
                var root = Path.GetPathRoot(full);
                if (full.Length > (root ?? string.Empty).Length)
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return full;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        /// <summary>정리된 경로가 지금 디스크에서 파일인지 폴더인지.</summary>
        public static Kind Classify(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
                return Kind.None;
            if (Directory.Exists(fullPath))
                return Kind.Folder;
            if (File.Exists(fullPath))
                return Kind.File;
            return Kind.None;
        }

        /// <summary>클립보드 글자에서 "경로 열기" 입력란 초기값으로 쓸 만한 경로(존재하는 것만)를 고른다.</summary>
        public static string SuggestFromText(string text)
        {
            var path = Normalize(text);
            return Classify(path) == Kind.None ? null : path;
        }

        /// <summary>끌어다 놓은 경로들을 정리하고 중복·없는 경로를 뺀다(순서 유지).</summary>
        public static IReadOnlyList<string> CleanDropped(IEnumerable<string> paths)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (paths == null)
                return result;
            foreach (var raw in paths)
            {
                var path = Normalize(raw);
                if (path == null || Classify(path) == Kind.None || !seen.Add(path))
                    continue;
                result.Add(path);
            }
            return result;
        }

        private static string FirstNonEmptyLine(string text)
        {
            foreach (var line in text.Split('\n'))
            {
                if (line.Trim().Length > 0)
                    return line.TrimEnd('\r');
            }
            return string.Empty;
        }
    }
}
