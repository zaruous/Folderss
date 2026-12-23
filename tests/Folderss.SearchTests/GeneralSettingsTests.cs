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

        [Theory]
        [InlineData(5, 5)]
        [InlineData(10, 10)]
        [InlineData(1, 1)]
        [InlineData(50, 10)]
        [InlineData(0, 1)]
        public void RestoredDrafts_RoundTripClamped(int saved, int expected)
        {
            var path = Path.Combine(_dir, "drafts.xml");
            GeneralSettingsService.Save(new GeneralSettings { RestoredDrafts = saved }, path);
            Assert.Equal(expected, GeneralSettingsService.Load(path).RestoredDrafts);
            Assert.Equal(5, GeneralSettingsService.Load(Path.Combine(_dir, "none.xml")).RestoredDrafts);
        }

        [Fact]
        public void CheckUpdateOnStartup_DefaultsOn()
        {
            Assert.True(new GeneralSettings().CheckUpdateOnStartup);
            Assert.True(GeneralSettingsService.Load(Path.Combine(_dir, "none.xml")).CheckUpdateOnStartup);

            // 이 설정이 생기기 전에 저장한 파일(속성 없음)도 켜짐
            var path = Path.Combine(_dir, "general-settings.xml");
            File.WriteAllText(path, "<general fontSize=\"14\"/>");
            Assert.True(GeneralSettingsService.Load(path).CheckUpdateOnStartup);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CheckUpdateOnStartup_RoundTrip(bool value)
        {
            var path = Path.Combine(_dir, "general-settings.xml");
            GeneralSettingsService.Save(new GeneralSettings { CheckUpdateOnStartup = value }, path);
            Assert.Equal(value, GeneralSettingsService.Load(path).CheckUpdateOnStartup);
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
