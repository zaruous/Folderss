using System;
using System.IO;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    /// <summary>`+ 새 패널` ▾ 경로 열기·끌어다 놓기에서 쓰는 경로 정리/분류.</summary>
    public sealed class ExternalPathInputTests : IDisposable
    {
        private readonly string _root;
        private readonly string _file;

        public ExternalPathInputTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "folderss-extpath-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "하위 폴더"));
            _file = Path.Combine(_root, "하위 폴더", "메모 1.txt");
            File.WriteAllText(_file, "x");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\"\"")]
        [InlineData(@"relative\path.txt")]
        [InlineData("https://example.com/a.txt")]
        public void Normalize_NotAPath_ReturnsNull(string input)
        {
            Assert.Null(ExternalPathInput.Normalize(input));
        }

        [Fact]
        public void Normalize_StripsQuotesWhitespaceAndTrailingSeparator()
        {
            Assert.Equal(@"C:\a b\c.txt", ExternalPathInput.Normalize("  \"" + @"C:\a b\c.txt" + "\"  "));
            Assert.Equal(@"C:\a b", ExternalPathInput.Normalize(@"C:\a b\"));
            Assert.Equal(@"C:\", ExternalPathInput.Normalize(@"C:\"));
            Assert.Equal(@"C:\a\c", ExternalPathInput.Normalize(@"C:\a\b\..\c"));
        }

        [Fact]
        public void Normalize_UsesFirstNonEmptyLine()
        {
            Assert.Equal(@"C:\first", ExternalPathInput.Normalize("\r\n  " + @"C:\first" + "\r\n" + @"C:\second"));
        }

        [Fact]
        public void Normalize_ExpandsEnvironmentAndFileUri()
        {
            var temp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
            Assert.Equal(temp, ExternalPathInput.Normalize("%TEMP%"));
            Assert.Equal(@"C:\a b\c.txt", ExternalPathInput.Normalize("file:///C:/a%20b/c.txt"));
        }

        [Fact]
        public void Classify_FileFolderMissing()
        {
            Assert.Equal(ExternalPathInput.Kind.File, ExternalPathInput.Classify(_file));
            Assert.Equal(ExternalPathInput.Kind.Folder, ExternalPathInput.Classify(_root));
            Assert.Equal(ExternalPathInput.Kind.None, ExternalPathInput.Classify(Path.Combine(_root, "없음.txt")));
            Assert.Equal(ExternalPathInput.Kind.None, ExternalPathInput.Classify(null));
        }

        [Fact]
        public void SuggestFromText_OnlyExistingPaths()
        {
            Assert.Equal(_file, ExternalPathInput.SuggestFromText("\"" + _file + "\""));
            Assert.Null(ExternalPathInput.SuggestFromText("그냥 글자"));
            Assert.Null(ExternalPathInput.SuggestFromText(Path.Combine(_root, "없음.txt")));
        }

        [Fact]
        public void CleanDropped_RemovesMissingAndDuplicates_KeepsOrder()
        {
            var result = ExternalPathInput.CleanDropped(new[]
            {
                _file, Path.Combine(_root, "없음.txt"), _root + "\\", _file.ToUpperInvariant(), null
            });
            Assert.Equal(new[] { _file, _root }, result);
        }
    }
}
