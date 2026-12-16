using System;
using System.IO;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    /// <summary>일반 설정(프로그램 글꼴·기본 글자 크기) 저장·읽기 왕복과 크기 범위 검사.</summary>
    public sealed class GeneralSettingsTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "folderss-general-settings-" + Guid.NewGuid().ToString("N"));

        public GeneralSettingsTests()
        {
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            Directory.Delete(_dir, true);
        }

        [Fact]
        public void MissingFile_UsesDefaults()
        {
            var settings = GeneralSettingsService.Load(Path.Combine(_dir, "none.xml"));
            Assert.Null(settings.FontFamily);
            Assert.Null(settings.FontSize);
        }

        [Fact]
        public void SaveLoad_RoundTrip()
        {
            var path = Path.Combine(_dir, "general-settings.xml");
            GeneralSettingsService.Save(new GeneralSettings { FontFamily = "Malgun Gothic", FontSize = 14.5 }, path);

            var loaded = GeneralSettingsService.Load(path);
            Assert.Equal("Malgun Gothic", loaded.FontFamily);
            Assert.Equal(14.5, loaded.FontSize);
        }

        [Fact]
        public void SaveLoad_DefaultsStayDefault()
        {
            var path = Path.Combine(_dir, "general-settings.xml");
            GeneralSettingsService.Save(new GeneralSettings(), path);

            var loaded = GeneralSettingsService.Load(path);
            Assert.Null(loaded.FontFamily);
            Assert.Null(loaded.FontSize);
        }

        [Fact]
        public void Load_OutOfRangeSize_FallsBackToDefault()
        {
            var path = Path.Combine(_dir, "general-settings.xml");
            File.WriteAllText(path, "<general fontSize=\"200\"/>");
            Assert.Null(GeneralSettingsService.Load(path).FontSize);
        }

        [Theory]
        [InlineData("13", true)]
        [InlineData("8", true)]
        [InlineData("32", true)]
        [InlineData("7.9", false)]
        [InlineData("33", false)]
        [InlineData("abc", false)]
        [InlineData("", false)]
        [InlineData("NaN", false)]
        public void TryParseFontSize_Range(string text, bool expected)
        {
            Assert.Equal(expected, GeneralSettingsService.TryParseFontSize(text, out _));
        }
    }
}
