using System;
using System.Collections;
using System.Collections.Generic;

namespace Folderss.Services
{
    /// <summary>
    /// 이미 읽어 둔 트리 항목을 디스크의 하위 폴더 목록에 맞춘다 (순수 로직).
    /// 그대로인 항목은 건드리지 않으므로 펼침·선택 상태가 유지된다.
    /// </summary>
    public static class FolderTreeMerge
    {
        /// <param name="items">트리 항목 목록. <paramref name="diskPaths"/>와 같은 순서로 정렬돼 있어야 한다.</param>
        /// <param name="diskPaths">디스크의 하위 폴더 경로(표시 순서).</param>
        /// <returns>항목을 빼거나 넣었으면 true.</returns>
        public static bool Apply(IList items, IList<string> diskPaths, Func<object, string> pathOf, Func<string, object> create)
        {
            var changed = false;
            // 대소문자만 바꾼 이름 변경도 표시에 반영되도록 대소문자를 구분해 비교한다.
            var onDisk = new HashSet<string>(diskPaths, StringComparer.Ordinal);
            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (onDisk.Contains(pathOf(items[i]) ?? string.Empty))
                    continue;
                items.RemoveAt(i);
                changed = true;
            }

            for (var i = 0; i < diskPaths.Count; i++)
            {
                if (i < items.Count && string.Equals(pathOf(items[i]), diskPaths[i], StringComparison.Ordinal))
                    continue;
                items.Insert(i, create(diskPaths[i]));
                changed = true;
            }
            return changed;
        }
    }
}
