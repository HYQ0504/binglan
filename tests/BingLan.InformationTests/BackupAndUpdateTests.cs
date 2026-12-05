using System.IO;
using BingLan.Core.Models;
using BingLan.Core.Services;
using static BingLan.InformationTests.TestSupport;

namespace BingLan.InformationTests;

internal static class BackupAndUpdateTests
{
    // 每日自动备份：一天一份，隔天再写一份，文件名带日期。
    public static void DailyBackupWritesOncePerDay()
    {
        var folder = Path.Combine(Path.GetTempPath(), "binglan-daily-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalStateStore(folder);
            var state = LocalStateStore.CreateDefault();

            var first = store.CreateDailyBackup(state, new DateTime(2026, 12, 5, 9, 0, 0));
            Assert(first is not null, "当天第一份每日备份应当写出来");
            Assert(File.Exists(first!), "每日备份文件应存在");
            Assert(
                Path.GetFileName(first!).StartsWith("widgets-daily-20261205", StringComparison.Ordinal),
                "每日备份文件名应带当天日期");

            var sameDay = store.CreateDailyBackup(state, new DateTime(2026, 12, 5, 18, 30, 0));
            Assert(sameDay is null, "同一天不应写第二份每日备份");

            var nextDay = store.CreateDailyBackup(state, new DateTime(2026, 12, 6, 8, 0, 0));
            Assert(nextDay is not null, "隔天应当再写一份每日备份");
            AssertEqual(2, store.ListBackups().Count, "备份目录里应有两份每日备份");
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }

    // 官方 tag 解析与提醒判定：按版本号比较，不是按字符串；同一版本只提醒一次。
    public static void OfficialTagParsingAndNotifyRule()
    {
        AssertEqual(new Version(0, 9, 15), OfficialUpdateRules.ParseTag("v0.9.15"), "v 前缀能解析");
        AssertEqual(new Version(0, 9, 15), OfficialUpdateRules.ParseTag("0.9.15"), "无前缀也能解析");
        Assert(OfficialUpdateRules.ParseTag("nightly") is null, "非版本号 tag 应忽略");

        const string json = """
        [
          { "name": "v0.9.9" },
          { "name": "v0.9.10" },
          { "name": "v0.10.0" },
          { "name": "nightly" },
          { "commit": { "sha": "abc" } }
        ]
        """;
        var names = OfficialUpdateRules.ParseTagNames(json);
        AssertEqual(4, names.Count, "只收 name 字段");
        AssertEqual(new Version(0, 10, 0), OfficialUpdateRules.Latest(names), "按版本号取最大（0.10.0 比 0.9.10 新）");
        Assert(OfficialUpdateRules.ParseTagNames("not json").Count == 0, "坏 JSON 返回空");

        var current = new Version(0, 9, 14);
        Assert(OfficialUpdateRules.ShouldNotify(new Version(0, 9, 15), current, null), "官方更新且没提醒过 → 提醒");
        Assert(!OfficialUpdateRules.ShouldNotify(new Version(0, 9, 15), current, "v0.9.15"), "同一版本提醒过就不再提");
        Assert(!OfficialUpdateRules.ShouldNotify(new Version(0, 9, 14), current, null), "同版本不提醒");
        Assert(!OfficialUpdateRules.ShouldNotify(new Version(0, 9, 13), current, null), "官方更旧不提醒");
        Assert(!OfficialUpdateRules.ShouldNotify(null, current, null), "解析不出最新版就不提醒");
    }
}
