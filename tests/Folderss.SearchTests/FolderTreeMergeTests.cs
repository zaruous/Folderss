using System.Collections.Generic;
using System.Linq;
using Folderss.Services;
using Xunit;

namespace Folderss.SearchTests
{
    public class FolderTreeMergeTests
    {
        private sealed class Node
        {
            public string Path;
        }

        private static List<object> Nodes(params string[] paths) =>
            paths.Select(path => (object)new Node { Path = path }).ToList();

        private static bool Apply(List<object> items, params string[] disk) =>
            FolderTreeMerge.Apply(items, disk, item => ((Node)item).Path, path => new Node { Path = path });

        private static string[] Paths(List<object> items) => items.Select(item => ((Node)item).Path).ToArray();

        [Theory]
        [InlineData(new[] { "a", "c" }, new[] { "a", "b", "c" })]   // 새 폴더(가운데)
        [InlineData(new[] { "b" }, new[] { "a", "b", "c" })]        // 새 폴더(앞·뒤)
        [InlineData(new[] { "a", "c" }, new[] { "b", "c" })]        // 이름 변경 a → b
        [InlineData(new[] { "a", "b" }, new[] { "A", "b" })]        // 대소문자만 변경
        [InlineData(new[] { "a", "b" }, new[] { "b" })]             // 삭제
        [InlineData(new[] { "a", "b" }, new string[0])]
        [InlineData(new string[0], new[] { "a", "b" })]
        public void Apply_MatchesDisk_KeepsUnchangedItems(string[] loaded, string[] disk)
        {
            var items = Nodes(loaded);
            var before = items.ToList();

            Assert.True(Apply(items, disk));

            Assert.Equal(disk, Paths(items));
            foreach (var kept in before.Where(item => disk.Contains(((Node)item).Path)))
                Assert.Contains(items, item => ReferenceEquals(item, kept));
        }

        [Fact]
        public void Apply_SameContents_ReportsNoChange()
        {
            var items = Nodes("a", "b");
            Assert.False(Apply(items, "a", "b"));
            Assert.Equal(new[] { "a", "b" }, Paths(items));
        }
    }
}
