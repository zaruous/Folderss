using System;
using System.Globalization;
using System.IO;
using System.Xml;

namespace Folderss.Services
{
    /// <summary>설정 창 "일반" 탭: 프로그램 전체 글꼴과 기본 글자 크기(비워 두면(null) 지금까지와 같은 기본값), 시작 시 업데이트 확인.</summary>
    public sealed class GeneralSettings
    {
        public const double MinFontSize = 8;
        public const double MaxFontSize = 32;

        /// <summary>글꼴 이름. null이면 테마의 <c>AppFontFamily</c>.</summary>
        public string FontFamily { get; set; }

        /// <summary>기본 글자 크기(pt가 아닌 WPF 단위). null이면 창마다 원래 크기.</summary>
        public double? FontSize { get; set; }

        /// <summary>프로그램을 시작할 때 새 버전을 확인해 알린다. 기본 켜짐(파일에는 끈 경우만 남긴다).</summary>
        public bool CheckUpdateOnStartup { get; set; } = true;

        public const int DefaultRestoredDrafts = 5;
        public const int MaxRestoredDrafts = 10;

        /// <summary>시작할 때 다시 여는 저장 안 한 새 문서 수(1~<see cref="MaxRestoredDrafts"/>). 나머지는 최근 조회 이력에서 연다.</summary>
        public int RestoredDrafts { get; set; } = DefaultRestoredDrafts;

        public GeneralSettings Clone() => (GeneralSettings)MemberwiseClone();
    }

    /// <summary><c>%LOCALAPPDATA%\Folderss\general-settings.xml</c>에 저장한다.</summary>
    public static class GeneralSettingsService
    {
        public static readonly string DefaultConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Folderss", "general-settings.xml");

        private static GeneralSettings _current;

        public static GeneralSettings Current
        {
            get { return _current ?? (_current = Load(DefaultConfigPath)); }
        }

        public static GeneralSettings Load(string path)
        {
            var settings = new GeneralSettings();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return settings;

            try
            {
                var doc = new XmlDocument();
                doc.Load(path);
                var root = doc.DocumentElement;
                if (root == null)
                    return settings;

                var family = root.GetAttribute("fontFamily").Trim();
                settings.FontFamily = family.Length == 0 ? null : family;
                if (TryParseFontSize(root.GetAttribute("fontSize"), out var size))
                    settings.FontSize = size;
                // 값이 없거나 알 수 없으면 켜짐(기본).
                settings.CheckUpdateOnStartup = !string.Equals(root.GetAttribute("checkUpdateOnStartup").Trim(), "false", StringComparison.OrdinalIgnoreCase);
                if (int.TryParse(root.GetAttribute("restoredDrafts"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var drafts))
                    settings.RestoredDrafts = Math.Clamp(drafts, 1, GeneralSettings.MaxRestoredDrafts);
            }
            catch (Exception ex)
            {
                // 읽기 실패는 기본값으로 동작한다(다른 설정 서비스와 같음).
                System.Diagnostics.Debug.WriteLine(Path.GetFileName(path) + " 읽기 실패: " + ex);
            }
            return settings;
        }

        /// <summary>파일에 저장하고 <see cref="Current"/>를 바꾼다. 실패는 예외로 알린다.</summary>
        public static void Save(GeneralSettings settings)
        {
            _current = settings.Clone();
            Save(settings, DefaultConfigPath);
        }

        public static void Save(GeneralSettings settings, string path)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            var doc = new XmlDocument();
            var root = doc.CreateElement("general");
            if (!string.IsNullOrWhiteSpace(settings.FontFamily))
                root.SetAttribute("fontFamily", settings.FontFamily.Trim());
            if (settings.FontSize.HasValue)
                root.SetAttribute("fontSize", settings.FontSize.Value.ToString(CultureInfo.InvariantCulture));
            if (!settings.CheckUpdateOnStartup)
                root.SetAttribute("checkUpdateOnStartup", "false");
            if (settings.RestoredDrafts != GeneralSettings.DefaultRestoredDrafts)
                root.SetAttribute("restoredDrafts", settings.RestoredDrafts.ToString(CultureInfo.InvariantCulture));
            doc.AppendChild(root);
            SettingsFile.Write(path, doc.Save);
        }

        /// <summary>범위(<see cref="GeneralSettings.MinFontSize"/>~<see cref="GeneralSettings.MaxFontSize"/>) 안의 숫자면 true.</summary>
        public static bool TryParseFontSize(string text, out double size)
        {
            size = 0;
            if (string.IsNullOrWhiteSpace(text)
                || !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || double.IsNaN(value)
                || value < GeneralSettings.MinFontSize
                || value > GeneralSettings.MaxFontSize)
                return false;
            size = value;
            return true;
        }
    }
}
