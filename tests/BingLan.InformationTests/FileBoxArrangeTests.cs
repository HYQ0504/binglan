using BingLan.Core.Models;
using BingLan.Core.Services;
using static BingLan.InformationTests.TestSupport;

namespace BingLan.InformationTests;

internal static class FileBoxArrangeTests
{
    // 收纳盒「拖入后自动归位」：按类型排序时图片/文档/压缩包各归各堆，关掉则保留原顺序。
    public static void AutoArrangeSortsOnlyWhenEnabled()
    {
        var box = new FileBoxState
        {
            Items =
            [
                Item(@"C:\demo\report.pdf", 0),
                Item(@"C:\demo\photo.JPG", 1),
                Item(@"C:\demo\backup.zip", 2)
            ]
        };

        // 默认关闭：不动用户自己的摆放。
        FileMappingService.AutoArrange(box);
        Assert(FirstPath(box).EndsWith("report.pdf", StringComparison.Ordinal), "关闭时应保持原顺序");

        // 只是开了开关但没选排序方式，也不该动。
        box.ArrangementMode = FileMappingSortMode.Manual;
        box.AutoArrange = true;
        FileMappingService.AutoArrange(box);
        Assert(FirstPath(box).EndsWith("report.pdf", StringComparison.Ordinal), "手动模式不应重排");

        // 按类型：扩展名升序，.JPG 排到 .pdf、.zip 前面。
        box.ArrangementMode = FileMappingSortMode.Type;
        FileMappingService.AutoArrange(box);
        var ordered = box.Items.OrderBy(x => x.Order).Select(x => x.Path).ToList();
        Assert(ordered[0].EndsWith("photo.JPG", StringComparison.Ordinal), "按类型应把 jpg 排在最前");
        Assert(ordered[1].EndsWith("report.pdf", StringComparison.Ordinal), "按类型 pdf 排第二");
        Assert(ordered[2].EndsWith("backup.zip", StringComparison.Ordinal), "按类型 zip 排最后");
        Assert(box.Items.Select(x => x.Order).OrderBy(x => x).SequenceEqual([0, 1, 2]), "重排后 Order 应重新连号");
    }

    private static string FirstPath(FileBoxState box) =>
        box.Items.OrderBy(x => x.Order).First().Path;

    private static FileMappingState Item(string path, int order) => new() { Path = path, Order = order };
}
