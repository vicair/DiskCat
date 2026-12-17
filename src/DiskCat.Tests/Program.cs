using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Services;
using DiskCat.Core.Storage;
using Microsoft.Win32.SafeHandles;

namespace DiskCat.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var sandboxRoot = Path.Combine(Path.GetTempPath(), "DiskCat_Test_" + Guid.NewGuid().ToString("N")[..8]);
        // Prefer running inside workspace temp if %TEMP% is outside or restricted; try local workspace first!
        var localSandbox = Path.Combine(AppContext.BaseDirectory, "_test_sandbox_" + Guid.NewGuid().ToString("N")[..6]);
        sandboxRoot = localSandbox;
        Directory.CreateDirectory(sandboxRoot);

        Console.WriteLine($"[DiskCat E2E Verification] Sandbox: {sandboxRoot}");

        try
        {
            var storeDir = Path.Combine(sandboxRoot, "_appdata");
            var store = new AppDataStore(storeDir);
            var quarantine = new QuarantineService(store);
            var scanner = new SpaceScannerService(store);
            var ruleCleaner = new RuleCleanerService(store, quarantine);
            var mover = new JunctionMoverService(store, quarantine, new TestVolumes().ForSandbox(store));
            var snapshots = new SnapshotDiffService(store, scanner);
            var deduper = new DuplicateFinderService(store);

            RunTest("1. PathGuard 安全护栏测试", () => TestPathGuard(store));
            await RunTestAsync("2. SpaceScanner 多线程扫描 + 软链接死循环免疫测试", () => TestSpaceScannerAndJunctionLoop(sandboxRoot, scanner));
            RunTest("3. Quarantine 隔离 -> 还原 -> 冲突保护 -> 彻底清空测试", () => TestQuarantineLifecycle(sandboxRoot, store, quarantine));
            await RunTestAsync("4. RuleCleaner 规则通配符 + 排除保护 + 仅清内容测试", () => TestRuleCleaner(sandboxRoot, store, ruleCleaner, quarantine));
            await RunTestAsync("5. JunctionMover 锁定回滚 + 5步无损搬家 + 一键搬回测试", () => TestJunctionMover(sandboxRoot, mover, quarantine));
            await RunTestAsync("6. SnapshotDiff 轻量快照拍摄与净增长对比测试", () => TestSnapshotDiff(sandboxRoot, snapshots));
            await RunTestAsync("7. DuplicateFinder 三级漏斗精确查重与防误判测试", () => TestDuplicateFinder(sandboxRoot, deduper));
            await RunTestAsync("8. 高速批处理 + 整目录原子换壳 + 中途安全停止一致性测试", () => TestFastBatchSwapAndCancel(sandboxRoot, store, ruleCleaner, quarantine));
            await RunTestAsync("9. [QA #1] 并发 PurgeEntries / RestoreEntries 与 MoveToQuarantine 清单一致性测试", () => TestConcurrentQuarantineManifestConsistency(sandboxRoot));
            await RunTestAsync("10. [QA #2] PathGuard 全盘系统目录/聊天Msg无尾斜杠/白名单缓存本体护栏测试", () => TestPathGuardBlindSpots(sandboxRoot));
            await RunTestAsync("11. [QA #3] JunctionMover 拒绝含嵌套 NTFS Junction 的源目录与目标目录测试", () => TestJunctionMoverRejectsNestedReparsePoints(sandboxRoot, mover));
            RunTest("12. [QA #4] 跨盘 RestoreEntries 遇 IOException 清理半成品回归测试", () => TestCrossVolumeRestoreCleansPartialOnIoError(sandboxRoot));
            RunTest("13. [QA #5] BuildWslCompactScript 特殊字符单引号 here-string PowerShell 实测验证", () => TestWslCompactScriptEscaping());
            RunTest("14. [QA #6] rules.json 损坏备份告警与 audit.ndjson 逐行容错测试", () => TestStorageCorruptFallbackAndAuditLineTolerance(sandboxRoot));
            await RunTestAsync("15. [v1.1 UX] 规则单路径条目计数（排除/保护/软链）与资源管理器路径解析测试", () => TestRulePathCountsAndExplorerResolve(sandboxRoot));
            await RunTestAsync("16. QQ / 微信迁移配置、模板、计数与重扫", () => TestChatResolution(sandboxRoot));
            await RunTestAsync("17. 聊天库、临时文件身份与隔离还原", () => TestChatProtection(sandboxRoot));
            await RunTestAsync("18. 搬家推荐与手选目标盘矩阵", () => TestMoverPolicy(sandboxRoot));
            await RunTestAsync("19. 搬家预检、掉盘和换卷保护", () => TestMoverVolumeChanges(sandboxRoot));
        }
        finally
        {
            try
            {
                if (Directory.Exists(sandboxRoot))
                    QuarantineService.SafeDeleteDirectoryNoFollow(sandboxRoot);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WARN] Cleanup sandbox warning: {ex.Message}");
            }
        }

        Console.WriteLine($"\n===============================");
        Console.WriteLine($"PASSED: {_passed}, FAILED: {_failed}");
        Console.WriteLine($"===============================");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action action)
    {
        try
        {
            action();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static async Task RunTestAsync(string name, Func<Task> action)
    {
        try
        {
            await action();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void TestPathGuard(AppDataStore store)
    {
        Assert(PathGuard.IsHardProtected(@"C:\", out _), "C:\\ must be protected");
        Assert(PathGuard.IsHardProtected(@"C:\Windows\System32", out _), "System32 must be protected");
        Assert(PathGuard.IsHardProtected(@"C:\Windows\WinSxS\foo", out _), "WinSxS must be protected");
        Assert(PathGuard.IsHardProtected(@"C:\ProgramData\Microsoft\Windows Defender\Scans", out _), "Defender must be protected");
        Assert(!PathGuard.IsHardProtected(@"C:\Windows\Temp\abc.tmp", out _), "Windows\\Temp cache should be allowed");
        Assert(PathGuard.IsProtectedChatData(@"C:\Users\me\Documents\WeChat Files\wxid_1\Msg\MicroMsg.db"), "WeChat Msg db must be protected");
        Assert(!PathGuard.IsSafeToRelocate(@"C:\Windows\System32", @"D:\Moved", store.BaseDirectory, out _), "System32 cannot be relocated");
    }

    private static async Task TestSpaceScannerAndJunctionLoop(string sandbox, SpaceScannerService scanner)
    {
        var scanDir = Path.Combine(sandbox, "scan_case");
        var subA = Path.Combine(scanDir, "SubA");
        var externalDir = Path.Combine(sandbox, "external_big");
        Directory.CreateDirectory(subA);
        Directory.CreateDirectory(externalDir);

        File.WriteAllBytes(Path.Combine(scanDir, "root_100k.bin"), new byte[100_000]);
        File.WriteAllBytes(Path.Combine(subA, "sub_250k.bin"), new byte[250_000]);
        File.WriteAllBytes(Path.Combine(externalDir, "ext_500k.bin"), new byte[500_000]);

        // Create both a cycle junction (back to scanDir!) and an external junction
        Win32Native.CreateJunction(Path.Combine(subA, "loop_link"), scanDir);
        Win32Native.CreateJunction(Path.Combine(scanDir, "ext_link"), externalDir);

        var res = await scanner.ScanAsync(scanDir);
        Assert(res.Root.SizeBytes == 350_000, $"Expected exact 350000 bytes (ignoring junctions), got {res.Root.SizeBytes}");
        Assert(res.TotalFiles == 2, $"Expected 2 real files, got {res.TotalFiles}");
        Assert(res.SkippedEntries >= 2, $"Expected >=2 skipped junctions, got {res.SkippedEntries}");
        Assert(res.TopFiles.Count >= 1 && res.TopFiles[0].Name == "sub_250k.bin", "TopFiles ordering mismatch");
        Assert(res.TopFiles[0].Parent is not null && string.Equals(res.TopFiles[0].Parent!.Name, "SubA", StringComparison.OrdinalIgnoreCase),
            "TopFiles node must retain its Parent tree reference");

        // Clean junctions cleanly
        Win32Native.DeleteJunctionStubOnly(Path.Combine(subA, "loop_link"));
        Win32Native.DeleteJunctionStubOnly(Path.Combine(scanDir, "ext_link"));
        Assert(File.Exists(Path.Combine(externalDir, "ext_500k.bin")), "External file must survive junction deletion");
    }

    private static void TestQuarantineLifecycle(string sandbox, AppDataStore store, QuarantineService quarantine)
    {
        var qWork = Path.Combine(sandbox, "q_case");
        Directory.CreateDirectory(qWork);
        var file1 = Path.Combine(qWork, "demo.txt");
        File.WriteAllText(file1, "hello-diskcat-quarantine");

        // Move to quarantine
        var entry = quarantine.MoveToQuarantine(file1, "UnitTest", "测试隔离", out var err);
        Assert(entry is not null, $"MoveToQuarantine failed: {err}");
        Assert(!File.Exists(file1), "Original file should be moved out");
        Assert(File.Exists(entry!.QuarantinePath), "File should exist inside quarantine");

        // Restore back
        var restoreRes = quarantine.RestoreEntries([entry.Id]);
        Assert(restoreRes.SucceededCount == 1, "Restore should succeed");
        Assert(File.Exists(file1) && File.ReadAllText(file1) == "hello-diskcat-quarantine", "Restored content mismatch");

        // Move a folder with a read-only file, then permanently purge
        var dirRo = Path.Combine(qWork, "ro_folder");
        Directory.CreateDirectory(dirRo);
        var roFile = Path.Combine(dirRo, "locked_ro.dat");
        File.WriteAllBytes(roFile, new byte[4096]);
        File.SetAttributes(roFile, FileAttributes.ReadOnly);

        var entry2 = quarantine.MoveToQuarantine(dirRo, "UnitTest", "测试彻底清空", out var err2);
        Assert(entry2 is not null, $"Folder quarantine failed: {err2}");

        var beforeFreed = store.LoadDashboardStats().TotalFreedBytes;
        var purgeRes = quarantine.PurgeEntries([entry2!.Id]);
        Assert(purgeRes.SucceededCount == 1, "Purge should succeed even with ReadOnly files");
        Assert(!Directory.Exists(entry2.QuarantinePath), "Purged quarantine path should be gone");
        Assert(store.LoadDashboardStats().TotalFreedBytes == beforeFreed + 4096, "Freed bytes stat did not increment");

        // Regression test (Item 3): Failed quarantine due to file lock must NOT leave empty folders in vault
        var lockedFile = Path.Combine(qWork, "locked_in_use.tmp");
        File.WriteAllBytes(lockedFile, new byte[1024]);
        var vaultDirsBefore = Directory.GetDirectories(store.DefaultQuarantineRoot).Length;
        using (var _ = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failedEntry = quarantine.MoveToQuarantine(lockedFile, "UnitTest", "测试占用失败不留空目录", out var lockErr);
            Assert(failedEntry is null, "Locked file should fail MoveToQuarantine");
            Assert(!string.IsNullOrWhiteSpace(lockErr), "Locked failure must report errorMessage");
        }
        var vaultDirsAfter = Directory.GetDirectories(store.DefaultQuarantineRoot).Length;
        Assert(vaultDirsAfter == vaultDirsBefore,
            $"Failed quarantine left orphan empty directory in vault! Before={vaultDirsBefore}, After={vaultDirsAfter}");

        // Regression test (Item 12): Same-second conflict restore of multiple entries with identical OriginalPath
        var conflictFile = Path.Combine(qWork, "same_path.txt");
        File.WriteAllText(conflictFile, "version-1");
        var q1 = quarantine.MoveToQuarantine(conflictFile, "UnitTest", "同路径第1次隔离", out var e1);
        Assert(q1 is not null, $"First conflict quarantine failed: {e1}");

        File.WriteAllText(conflictFile, "version-2");
        var q2 = quarantine.MoveToQuarantine(conflictFile, "UnitTest", "同路径第2次隔离", out var e2);
        Assert(q2 is not null, $"Second conflict quarantine failed: {e2}");

        // Occupy original path with version-3, then restore both q1 & q2 in the exact same batch/second
        File.WriteAllText(conflictFile, "version-3-live");
        var batchRestore = quarantine.RestoreEntries([q1!.Id, q2!.Id]);
        Assert(batchRestore.SucceededCount == 2 && batchRestore.SkippedCount == 0,
            $"Same-second conflict restore failed: Succeeded={batchRestore.SucceededCount}, Skipped={batchRestore.SkippedCount}, FirstErr={batchRestore.Failures.FirstOrDefault()?.Reason}");
        Assert(File.ReadAllText(conflictFile) == "version-3-live", "Live file at original path must not be overwritten");
        var restoredCopies = Directory.GetFiles(qWork, "same_path_restored_*.txt");
        Assert(restoredCopies.Length == 2, $"Expected 2 uniquely named restored copies, got {restoredCopies.Length}");
        var restoredContents = restoredCopies.Select(File.ReadAllText).OrderBy(x => x).ToArray();
        Assert(restoredContents[0] == "version-1" && restoredContents[1] == "version-2",
            $"Restored conflict contents mismatch: {string.Join(", ", restoredContents)}");

        // Regression test (Release hardening Item 1): Cross-volume directory quarantine atomic rename probe
        // When a single file inside the directory is locked, atomic staging probe must abort with 0 files lost & 0 vault residue
        var crossDir = Path.Combine(qWork, "cross_vol_dir");
        var crossSub = Path.Combine(crossDir, "nested");
        Directory.CreateDirectory(crossSub);
        var siblingFile = Path.Combine(crossDir, "sibling_ok.txt");
        var lockedChild = Path.Combine(crossSub, "in_use.dat");
        File.WriteAllText(siblingFile, "must-survive-intact");
        File.WriteAllBytes(lockedChild, new byte[2048]);

        var vaultDirsBeforeCross = Directory.GetDirectories(store.DefaultQuarantineRoot).Length;
        using (var _ = new FileStream(lockedChild, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var crossLockedEntry = quarantine.MoveToQuarantineCore(
                crossDir,
                "UnitTest",
                "跨盘目录内单文件占用试探",
                out var crossErr,
                bypassNonSystemChecks: false,
                forceCrossVolume: true);
            Assert(crossLockedEntry is null, "Cross-volume locked directory must be blocked by atomic staging probe");
            Assert(!string.IsNullOrWhiteSpace(crossErr), "Cross-volume locked failure must report error");
        }
        Assert(Directory.Exists(crossDir) && File.ReadAllText(siblingFile) == "must-survive-intact" && File.Exists(lockedChild),
            "Original directory and ALL sibling files MUST remain 100% intact when cross-volume atomic probe fails!");
        Assert(Directory.GetDirectories(qWork, "*.diskcat_qstage_*").Length == 0,
            "No leftover .diskcat_qstage_* directory should remain after failed probe");
        Assert(Directory.GetDirectories(store.DefaultQuarantineRoot).Length == vaultDirsBeforeCross,
            "Failed cross-volume probe must not leave empty folder in vault");

        // Now unlock and verify full cross-volume staging -> copy -> verify -> delete -> restore roundtrip
        var crossOkEntry = quarantine.MoveToQuarantineCore(
            crossDir,
            "UnitTest",
            "跨盘目录安全隔离",
            out var crossOkErr,
            bypassNonSystemChecks: false,
            forceCrossVolume: true);
        Assert(crossOkEntry is not null, $"Cross-volume unlocked directory quarantine failed: {crossOkErr}");
        Assert(!Directory.Exists(crossDir), "Source directory should be removed after verified cross-volume quarantine");
        Assert(Directory.GetDirectories(qWork, "*.diskcat_qstage_*").Length == 0, "Staged temp dir should be deleted");
        var crossRestore = quarantine.RestoreEntries([crossOkEntry!.Id]);
        Assert(crossRestore.SucceededCount == 1, "Cross-volume quarantined directory restore failed");
        Assert(File.ReadAllText(siblingFile) == "must-survive-intact" && new FileInfo(lockedChild).Length == 2048,
            "Restored cross-volume directory contents mismatch");

        // Regression test (Release hardening Item 4): Settings persistence, crash log & audit log rotation
        store.SaveSettings(new UserSettings { IsDarkTheme = true });
        Assert(store.LoadSettings().IsDarkTheme, "UserSettings.IsDarkTheme persistence failed");

        store.AppendCrashLog("UnitTest", new InvalidOperationException("simulated-crash-test"));
        Assert(File.Exists(store.CrashLogPath) && File.ReadAllText(store.CrashLogPath).Contains("simulated-crash-test"),
            "Crash log was not written properly");

        for (int i = 0; i < 60; i++)
        {
            store.AppendAuditLog(new AuditLogEntry
            {
                Action = "RotateTest",
                Module = "UnitTest",
                TargetPath = $"C:\\dummy\\file_{i}.tmp",
                Detail = new string('x', 80)
            });
        }
        store.RotateAuditLogIfExceeds(maxBytes: 1024, keepLines: 20);
        var rotatedLogs = store.LoadAuditLogs(100);
        Assert(rotatedLogs.Count == 20, $"Expected exactly 20 audit log lines after rotation, got {rotatedLogs.Count}");
    }

    private static async Task TestRuleCleaner(string sandbox, AppDataStore store, RuleCleanerService cleaner, QuarantineService quarantine)
    {
        var cacheBase = Path.Combine(sandbox, "rule_case", "Profile1", "Cache");
        var nestedProtectedDir = Path.Combine(cacheBase, "SubDir");
        var nestedChatDir = Path.Combine(cacheBase, "ChatSub");
        var nestedChatMsgDir = Path.Combine(nestedChatDir, "Msg");
        var nestedSafeDir = Path.Combine(cacheBase, "PureJunkDir");
        Directory.CreateDirectory(nestedProtectedDir);
        Directory.CreateDirectory(nestedChatMsgDir);
        Directory.CreateDirectory(nestedSafeDir);

        var junkFile = Path.Combine(cacheBase, "junk.tmp");
        var keepDb = Path.Combine(cacheBase, "important.db");
        var nestedJunk = Path.Combine(nestedProtectedDir, "junk.tmp");
        var nestedKeepDb = Path.Combine(nestedProtectedDir, "important.db");
        var chatTempLog = Path.Combine(nestedChatDir, "temp.log");
        var chatMsgDb = Path.Combine(nestedChatMsgDir, "MicroMsg.db");
        var pureJunkFile = Path.Combine(nestedSafeDir, "cache_blob.bin");

        File.WriteAllBytes(junkFile, new byte[12_345]);
        File.WriteAllBytes(keepDb, new byte[9_999]);
        File.WriteAllBytes(nestedJunk, new byte[5_000]);
        File.WriteAllBytes(nestedKeepDb, new byte[8_888]);
        File.WriteAllBytes(chatTempLog, new byte[2_000]);
        File.WriteAllBytes(chatMsgDb, new byte[7_777]);
        File.WriteAllBytes(pureJunkFile, new byte[3_000]);

        var customRules = new List<CleanupRule>
        {
            new()
            {
                Id = "test-rule-1",
                Name = "测试通配符与嵌套排除缓存",
                Group = "测试",
                Category = RuleCategory.SystemJunk,
                Risk = RiskLevel.Safe,
                PathPatterns = [Path.Combine(sandbox, "rule_case", "*", "Cache")],
                ExcludeSubstrings = [".db"],
                CleanContentsOnly = true,
                DefaultSelected = true,
                Enabled = true
            }
        };
        store.SaveRules(customRules);

        var matches = await cleaner.ScanRulesAsync([RuleCategory.SystemJunk]);
        Assert(matches.Count == 1, "Should find 1 rule");
        long expectedCleanBytes = 12_345 + 5_000 + 2_000 + 3_000;
        Assert(matches[0].TotalBytes == expectedCleanBytes,
            $"Expected {expectedCleanBytes} bytes (excluding nested .db & chat Msg db), got {matches[0].TotalBytes}");

        var cleanSummary = await cleaner.CleanSelectedRulesAsync(matches);
        Assert(cleanSummary.SucceededCount == 4 && cleanSummary.SkippedCount == 0,
            $"Expected 4 safe quarantined items (junk.tmp, SubDir\\junk.tmp, ChatSub\\temp.log, PureJunkDir), got Succeeded={cleanSummary.SucceededCount}, Skipped={cleanSummary.SkippedCount}");
        Assert(Directory.Exists(cacheBase), "CleanContentsOnly must keep parent Cache directory");
        Assert(!File.Exists(junkFile), "Top-level junk.tmp should be moved to quarantine");
        Assert(File.Exists(keepDb), "Top-level excluded .db file MUST remain untouched!");
        Assert(!File.Exists(nestedJunk), "Nested SubDir\\junk.tmp should be moved to quarantine");
        Assert(File.Exists(nestedKeepDb), "Nested SubDir\\important.db MUST remain intact!");
        Assert(!File.Exists(chatTempLog), "ChatSub\\temp.log should be moved to quarantine");
        Assert(File.Exists(chatMsgDb), "Nested ChatSub\\Msg\\MicroMsg.db MUST remain intact!");
        Assert(!Directory.Exists(nestedSafeDir), "PureJunkDir with no protected descendants should be quarantined cleanly");
    }

    private static async Task TestJunctionMover(string sandbox, JunctionMoverService mover, QuarantineService quarantine)
    {
        var srcDir = Path.Combine(sandbox, "mover_src", "BigAppCache");
        var subDir = Path.Combine(srcDir, "nested");
        var targetParent = Path.Combine(sandbox, "mover_dst");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(targetParent);

        File.WriteAllBytes(Path.Combine(srcDir, "a.bin"), new byte[32_000]);
        File.WriteAllText(Path.Combine(subDir, "config.json"), "{\"ok\":true}");

        // 1) Test lock rollback safety: hold an open file handle so Step 3 rename fails
        bool lockCaught = false;
        using (var lockStream = new FileStream(Path.Combine(srcDir, "a.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                await mover.MoveWithJunctionAsync(srcDir, targetParent);
            }
            catch (IOException)
            {
                lockCaught = true;
            }
        }
        Assert(lockCaught, "Locked folder should abort move cleanly");
        Assert(!Win32Native.IsReparsePoint(srcDir) && Directory.Exists(srcDir), "Source folder must remain intact after lock abort");
        Assert(!Directory.Exists(Path.Combine(targetParent, "BigAppCache")), "Partial target copy must be rolled back on abort");

        // 2) Execute full 5-step transactional move
        var moved = await mover.MoveWithJunctionAsync(srcDir, targetParent);
        Assert(Win32Native.IsReparsePoint(srcDir), "Original path must now be an NTFS Junction");
        var resolvedTarget = Win32Native.GetJunctionTarget(srcDir);
        Assert(string.Equals(resolvedTarget?.TrimEnd('\\'), moved.TargetPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
            $"Junction target mismatch: {resolvedTarget} vs {moved.TargetPath}");
        Assert(File.ReadAllText(Path.Combine(srcDir, "nested", "config.json")) == "{\"ok\":true}", "Reading through Junction failed");

        // Verify transparent write through Junction lands in TargetPath
        File.WriteAllText(Path.Combine(srcDir, "runtime_created.txt"), "written-via-junction");
        Assert(File.Exists(Path.Combine(moved.TargetPath, "runtime_created.txt")), "Write through Junction did not land in target!");
        Assert(!string.IsNullOrEmpty(moved.BackupQuarantineId), "Pre-move backup should be stored in Quarantine");

        // 3) Execute 1-click Move Back
        await mover.MoveBackAsync(moved.Id);
        Assert(!Win32Native.IsReparsePoint(srcDir) && Directory.Exists(srcDir), "After MoveBack, original path must be a real directory again");
        Assert(File.ReadAllText(Path.Combine(srcDir, "runtime_created.txt")) == "written-via-junction", "Files written while relocated must survive MoveBack");
    }

    private static async Task TestSnapshotDiff(string sandbox, SnapshotDiffService snapshots)
    {
        var snapRoot = Path.Combine(sandbox, "snap_case");
        var dirStable = Path.Combine(snapRoot, "Stable");
        var dirGrow = Path.Combine(snapRoot, "GrowingApp");
        Directory.CreateDirectory(dirStable);
        Directory.CreateDirectory(dirGrow);

        File.WriteAllBytes(Path.Combine(dirStable, "s.bin"), new byte[10_000]);
        File.WriteAllBytes(Path.Combine(dirGrow, "g1.bin"), new byte[10_000]);

        var snapA = await snapshots.CaptureSnapshotAsync(snapRoot, "SnapA", maxDepth: 3, minDirBytes: 0);

        File.WriteAllBytes(Path.Combine(dirGrow, "g2.bin"), new byte[250_000]);
        var snapB = await snapshots.CaptureSnapshotAsync(snapRoot, "SnapB", maxDepth: 3, minDirBytes: 0);

        var diff = snapshots.CompareSnapshots(snapA.Id, snapB.Id);
        Assert(diff.NetDeltaBytes == 250_000, $"Expected +250000 net delta, got {diff.NetDeltaBytes}");
        Assert(diff.Items.Count == 1 && diff.Items[0].Path.EndsWith("GrowingApp", StringComparison.OrdinalIgnoreCase),
            "Diff should pinpoint GrowingApp as the exact grower");

        // Regression test (Item 12): Reject comparing identical snapshot IDs and mismatched root paths
        bool sameIdRejected = false;
        try { snapshots.CompareSnapshots(snapA.Id, snapA.Id); }
        catch (InvalidOperationException) { sameIdRejected = true; }
        Assert(sameIdRejected, "CompareSnapshots must reject identical snapshot IDs");

        var otherRoot = Path.Combine(sandbox, "snap_other_root");
        Directory.CreateDirectory(otherRoot);
        File.WriteAllBytes(Path.Combine(otherRoot, "x.bin"), new byte[1024]);
        var snapOther = await snapshots.CaptureSnapshotAsync(otherRoot, "OtherRoot", maxDepth: 2, minDirBytes: 0);
        bool diffRootRejected = false;
        try { snapshots.CompareSnapshots(snapA.Id, snapOther.Id); }
        catch (InvalidOperationException) { diffRootRejected = true; }
        Assert(diffRootRejected, "CompareSnapshots must reject snapshots with different RootPath");
    }

    private static async Task TestDuplicateFinder(string sandbox, DuplicateFinderService deduper)
    {
        var dupDir = Path.Combine(sandbox, "dup_case");
        var sub1 = Path.Combine(dupDir, "deep", "sub");
        Directory.CreateDirectory(sub1);

        var payload = new byte[120_000];
        new Random(42).NextBytes(payload);

        var f1 = Path.Combine(dupDir, "copy1.bin");
        var f2 = Path.Combine(dupDir, "copy2.bin");
        var f3 = Path.Combine(sub1, "copy3.bin");
        File.WriteAllBytes(f1, payload);
        File.WriteAllBytes(f2, payload);
        File.WriteAllBytes(f3, payload);

        File.SetLastWriteTime(f1, DateTime.Now.AddDays(-5));
        File.SetLastWriteTime(f2, DateTime.Now.AddDays(-1));
        File.SetLastWriteTime(f3, DateTime.Now.AddDays(-3));

        // Sneaky near-duplicate: exact same length, same head/mid/tail 4KB, differs at byte 10_000!
        var sneaky = (byte[])payload.Clone();
        sneaky[10_000] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(dupDir, "sneaky_not_dup.bin"), sneaky);

        // Unique size file
        File.WriteAllBytes(Path.Combine(dupDir, "unique.bin"), new byte[77_777]);

        var groups = await deduper.FindDuplicatesAsync(dupDir, minSizeBytes: 10_000);
        Assert(groups.Count == 1, $"Expected exactly 1 duplicate group, got {groups.Count}");
        Assert(groups[0].Files.Count == 3, $"Expected 3 identical files (excluding sneaky file!), got {groups[0].Files.Count}");

        // Verify KeepNewest keeps f2
        DuplicateFinderService.ApplyAutoSelection(groups, DuplicateKeepStrategy.KeepNewest);
        var keptNewest = groups[0].Files.Single(f => !f.IsSelectedForQuarantine);
        Assert(string.Equals(keptNewest.FullPath, f2, StringComparison.OrdinalIgnoreCase), $"KeepNewest should keep f2, kept {keptNewest.FullPath}");

        // Verify KeepOldest keeps f1
        DuplicateFinderService.ApplyAutoSelection(groups, DuplicateKeepStrategy.KeepOldest);
        var keptOldest = groups[0].Files.Single(f => !f.IsSelectedForQuarantine);
        Assert(string.Equals(keptOldest.FullPath, f1, StringComparison.OrdinalIgnoreCase), $"KeepOldest should keep f1, kept {keptOldest.FullPath}");
    }

    private sealed class SyncProgress(Action<string> callback) : IProgress<string>
    {
        public void Report(string value) => callback(value);
    }

    private static async Task TestFastBatchSwapAndCancel(string sandbox, AppDataStore store, RuleCleanerService cleaner, QuarantineService quarantine)
    {
        // 1) Atomic O(1) directory swap-and-recreate for safe CleanContentsOnly cache folder (250 tiny files -> 1 vault entry!)
        var fastCache = Path.Combine(sandbox, "fast_swap_case", "ChromeCacheData");
        Directory.CreateDirectory(fastCache);
        for (int i = 0; i < 250; i++)
            File.WriteAllBytes(Path.Combine(fastCache, $"f_{i:D4}.cache"), new byte[512]);

        var swapRule = new List<CleanupRule>
        {
            new()
            {
                Id = "test-fast-swap",
                Name = "测试整目录极速换壳",
                Group = "测试",
                Category = RuleCategory.BrowserCache,
                Risk = RiskLevel.Safe,
                PathPatterns = [fastCache],
                CleanContentsOnly = true,
                DefaultSelected = true,
                Enabled = true
            }
        };
        store.SaveRules(swapRule);

        var entriesBeforeSwap = quarantine.GetAllEntries().Count;
        var matches = await cleaner.ScanRulesAsync([RuleCategory.BrowserCache]);
        Assert(matches.Count == 1 && matches[0].TotalBytes == 250 * 512, "Fast-swap scan total mismatch");

        var swapSummary = await cleaner.CleanSelectedRulesAsync(matches);
        Assert(swapSummary.SucceededCount == 1 && !swapSummary.WasCancelled,
            $"Expected 1 atomic swapped directory entry (not 250), got {swapSummary.SucceededCount}");
        Assert(Directory.Exists(fastCache) && Directory.GetFiles(fastCache).Length == 0,
            "Fast-swap must recreate empty placeholder folder at original path");

        var entriesAfterSwap = quarantine.GetAllEntries();
        Assert(entriesAfterSwap.Count == entriesBeforeSwap + 1, "Quarantine manifest should grow by exactly 1 entry for swapped dir");
        var swappedEntry = entriesAfterSwap.First(e => string.Equals(e.OriginalPath, PathGuard.Normalize(fastCache), StringComparison.OrdinalIgnoreCase));

        // Verify 1-click restore replaces empty placeholder in-place (exact original path!)
        var restoreSwap = quarantine.RestoreEntries([swappedEntry.Id]);
        Assert(restoreSwap.SucceededCount == 1 && Directory.GetFiles(fastCache).Length == 250,
            "Restoring atomic-swapped directory should restore all 250 files directly in-place");

        // 2) Batched persistence + Mid-batch safe cancellation consistency check
        var batchDir = Path.Combine(sandbox, "batch_cancel_case");
        Directory.CreateDirectory(batchDir);
        var batchFiles = new List<string>();
        for (int i = 0; i < 300; i++)
        {
            var p = Path.Combine(batchDir, $"item_{i:D3}.tmp");
            File.WriteAllBytes(p, new byte[256]);
            batchFiles.Add(p);
        }

        using var cts = new CancellationTokenSource();
        int reportHits = 0;
        var syncProg = new SyncProgress(_ =>
        {
            reportHits++;
            if (reportHits == 1)
            {
                // Let item #0 move cleanly, then exceed the 80ms throttle window so report #2 fires right before item #1
                Thread.Sleep(90);
            }
            else if (reportHits >= 2)
            {
                cts.Cancel();
            }
        });

        var batchSummary = quarantine.MoveBatchToQuarantine(batchFiles, "UnitTest", "中途取消一致性测试", syncProg, cts.Token);
        Assert(batchSummary.WasCancelled, "Batch quarantine should report WasCancelled=true");
        Assert(batchSummary.SucceededCount >= 1 && batchSummary.RemainingCount >= 1,
            $"Expected partial completion on cancel, got Succeeded={batchSummary.SucceededCount}, Remaining={batchSummary.RemainingCount}");
        Assert(batchSummary.SucceededCount + batchSummary.SkippedCount + batchSummary.RemainingCount == 300,
            "Batch counts must sum strictly to total input count");

        // Verify 100% manifest <-> disk consistency after mid-batch cancellation
        var manifestPaths = new HashSet<string>(
            quarantine.GetAllEntries().Select(e => e.OriginalPath),
            StringComparer.OrdinalIgnoreCase);

        foreach (var movedPath in batchSummary.SucceededPaths)
        {
            Assert(!File.Exists(movedPath), $"Moved path should no longer exist at source: {movedPath}");
            Assert(manifestPaths.Contains(PathGuard.Normalize(movedPath)),
                $"Moved path MUST be flushed to quarantine.json even when cancelled: {movedPath}");
        }

        var movedSet = new HashSet<string>(batchSummary.SucceededPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var untouched in batchFiles.Where(f => !movedSet.Contains(f)))
        {
            Assert(File.Exists(untouched), $"Untouched remaining file must stay intact on disk: {untouched}");
        }

        // 3) Finish moving remaining 200+ files in one shared batch folder (verifies shared batch folder & fast deferred flush)
        var remainingFiles = batchFiles.Where(File.Exists).ToList();
        var fullBatch = quarantine.MoveBatchToQuarantine(remainingFiles, "UnitTest", "批量缓冲落盘测试");
        Assert(!fullBatch.WasCancelled && fullBatch.SucceededCount == remainingFiles.Count,
            $"Expected all {remainingFiles.Count} remaining files moved, got {fullBatch.SucceededCount}");

        var allBatchEntries = quarantine.GetAllEntries()
            .Where(e => e.OriginalPath.StartsWith(PathGuard.Normalize(batchDir), StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert(allBatchEntries.Count == 300, $"Expected 300 manifest entries for batchDir, got {allBatchEntries.Count}");

        var distinctContainers = allBatchEntries
            .Select(e => Path.GetDirectoryName(e.QuarantinePath)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert(distinctContainers.Count <= 2,
            $"Batch items should share container folders (<=2 for 2 batch calls), got {distinctContainers.Count}");

        // 4) Mid-batch cancel on RestoreEntries preserves un-restored entries in manifest
        using var restoreCts = new CancellationTokenSource();
        var restoreProg = new SyncProgress(_ => restoreCts.Cancel());
        var partialRestore = quarantine.RestoreEntries(allBatchEntries.Select(e => e.Id), restoreProg, restoreCts.Token);
        Assert(partialRestore.WasCancelled && partialRestore.SucceededCount >= 1 && partialRestore.RemainingCount >= 1,
            $"Restore cancel mismatch: Cancelled={partialRestore.WasCancelled}, Succeeded={partialRestore.SucceededCount}, Remaining={partialRestore.RemainingCount}");
        var stillInVault = quarantine.GetAllEntries()
            .Count(e => e.OriginalPath.StartsWith(PathGuard.Normalize(batchDir), StringComparison.OrdinalIgnoreCase));
        Assert(stillInVault == partialRestore.RemainingCount,
            $"Un-restored entries must remain intact in quarantine.json! Expected {partialRestore.RemainingCount}, got {stillInVault}");
    }

    private static async Task TestConcurrentQuarantineManifestConsistency(string sandbox)
    {
        var caseRoot = Path.Combine(sandbox, "qa1_concurrent_manifest");
        var isolatedStore = new AppDataStore(Path.Combine(caseRoot, "_appdata"));
        var q = new QuarantineService(isolatedStore);

        var purgeSrcDir = Path.Combine(caseRoot, "to_purge");
        var addSrcDir = Path.Combine(caseRoot, "concurrent_add");
        var restoreSrcDir = Path.Combine(caseRoot, "to_restore");
        var addDuringRestoreDir = Path.Combine(caseRoot, "concurrent_add_restore");
        Directory.CreateDirectory(purgeSrcDir);
        Directory.CreateDirectory(addSrcDir);
        Directory.CreateDirectory(restoreSrcDir);
        Directory.CreateDirectory(addDuringRestoreDir);

        // Seed 25 items to purge
        var toPurgeEntries = new List<QuarantineEntry>();
        for (int i = 0; i < 25; i++)
        {
            var f = Path.Combine(purgeSrcDir, $"purge_{i:D2}.tmp");
            File.WriteAllBytes(f, new byte[1024]);
            var entry = q.MoveToQuarantine(f, "QA1", "seed-purge", out var err);
            Assert(entry is not null, $"Seed MoveToQuarantine failed: {err}");
            toPurgeEntries.Add(entry!);
        }

        // Prepare 25 new files to quarantine concurrently while PurgeEntries is running
        var addFiles = new List<string>();
        for (int i = 0; i < 25; i++)
        {
            var f = Path.Combine(addSrcDir, $"add_{i:D2}.tmp");
            File.WriteAllBytes(f, new byte[768]);
            addFiles.Add(f);
        }

        using var purgeStarted = new ManualResetEventSlim(false);
        using var concurrentAddsDone = new ManualResetEventSlim(false);
        int purgeCallbacks = 0;

        var purgeTask = Task.Run(() =>
        {
            var prog = new SyncProgress(_ =>
            {
                if (Interlocked.Increment(ref purgeCallbacks) == 1)
                {
                    purgeStarted.Set();
                    // Hold PurgeEntries mid-flight until concurrent adds have flushed to quarantine.json!
                    concurrentAddsDone.Wait(TimeSpan.FromSeconds(10));
                }
            });
            return q.PurgeEntries(toPurgeEntries.Select(e => e.Id), prog);
        });

        var addTask = Task.Run(() =>
        {
            Assert(purgeStarted.Wait(TimeSpan.FromSeconds(5)), "PurgeEntries did not enter progress loop in time");
            var addedIds = new List<string>();
            for (int i = 0; i < addFiles.Count; i++)
            {
                var e = q.MoveToQuarantine(addFiles[i], "QA1", "concurrent-add", out var err);
                Assert(e is not null, $"Concurrent MoveToQuarantine failed for item {i}: {err}");
                addedIds.Add(e!.Id);
            }
            concurrentAddsDone.Set();
            return addedIds;
        });

        await Task.WhenAll(purgeTask, addTask);
        Assert(purgeTask.Result.SucceededCount == 25 && purgeTask.Result.SkippedCount == 0,
            $"PurgeEntries failed: Succeeded={purgeTask.Result.SucceededCount}, Skipped={purgeTask.Result.SkippedCount}");

        var afterPurgeManifest = q.GetAllEntries();
        var addedIdSet = new HashSet<string>(addTask.Result, StringComparer.OrdinalIgnoreCase);
        Assert(afterPurgeManifest.Count == 25,
            $"Concurrent Purge+Move dropped or leaked manifest entries! Expected 25, got {afterPurgeManifest.Count}");
        foreach (var entry in afterPurgeManifest)
        {
            Assert(addedIdSet.Contains(entry.Id), $"Unexpected manifest entry left over: {entry.Id}");
            Assert(File.Exists(entry.QuarantinePath), $"Manifest entry missing on disk: {entry.QuarantinePath}");
        }
        foreach (var purged in toPurgeEntries)
        {
            Assert(!File.Exists(purged.QuarantinePath), $"Purged file still exists on disk: {purged.QuarantinePath}");
        }

        // Also verify concurrent RestoreEntries + MoveBatchToQuarantine preserves 100% manifest consistency
        var toRestoreEntries = new List<QuarantineEntry>();
        for (int i = 0; i < 10; i++)
        {
            var f = Path.Combine(restoreSrcDir, $"restore_{i:D2}.tmp");
            File.WriteAllBytes(f, new byte[512]);
            var e = q.MoveToQuarantine(f, "QA1", "seed-restore", out var err);
            Assert(e is not null, $"Seed restore entry failed: {err}");
            toRestoreEntries.Add(e!);
        }
        var batchFiles = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            var f = Path.Combine(addDuringRestoreDir, $"batch_{i:D2}.tmp");
            File.WriteAllBytes(f, new byte[512]);
            batchFiles.Add(f);
        }

        using var restoreStarted = new ManualResetEventSlim(false);
        using var batchAddsDone = new ManualResetEventSlim(false);
        int restoreCallbacks = 0;

        var restoreTask = Task.Run(() =>
        {
            var prog = new SyncProgress(_ =>
            {
                if (Interlocked.Increment(ref restoreCallbacks) == 1)
                {
                    restoreStarted.Set();
                    batchAddsDone.Wait(TimeSpan.FromSeconds(10));
                }
            });
            return q.RestoreEntries(toRestoreEntries.Select(e => e.Id), prog);
        });

        var batchAddTask = Task.Run(() =>
        {
            Assert(restoreStarted.Wait(TimeSpan.FromSeconds(5)), "RestoreEntries did not enter progress loop in time");
            var res = q.MoveBatchToQuarantine(batchFiles, "QA1", "concurrent-batch-add");
            batchAddsDone.Set();
            return res;
        });

        await Task.WhenAll(restoreTask, batchAddTask);
        Assert(restoreTask.Result.SucceededCount == 10 && batchAddTask.Result.SucceededCount == 10,
            $"Concurrent Restore+BatchMove mismatch: Restored={restoreTask.Result.SucceededCount}, Added={batchAddTask.Result.SucceededCount}");

        var finalManifest = q.GetAllEntries();
        Assert(finalManifest.Count == 35,
            $"Expected 35 manifest entries (25 previous + 10 batch added), got {finalManifest.Count}");
        foreach (var entry in finalManifest)
            Assert(File.Exists(entry.QuarantinePath), $"Final manifest entry missing on disk: {entry.QuarantinePath}");
    }

    private static async Task TestPathGuardBlindSpots(string sandbox)
    {
        var caseRoot = Path.Combine(sandbox, "qa2_pathguard");
        var isolatedStore = new AppDataStore(Path.Combine(caseRoot, "_appdata"));
        var q = new QuarantineService(isolatedStore);

        // 1) Volume-root OS folders blocked on ANY drive letter (not just C:\)
        Assert(PathGuard.IsHardProtected(@"D:\$Recycle.Bin", out _), @"D:\$Recycle.Bin must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"D:\$Recycle.Bin\S-1-5-21\file.tmp", out _), @"Subpaths under D:\$Recycle.Bin must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"D:\System Volume Information", out _), @"D:\System Volume Information must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"E:\Recovery\WindowsRE", out _), @"E:\Recovery must be hard-protected");

        // Dynamic Users root derived from UserProfile
        var derivedUsersRoot = Path.GetDirectoryName(PathGuard.Normalize(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        if (!string.IsNullOrEmpty(derivedUsersRoot))
            Assert(PathGuard.IsHardProtected(derivedUsersRoot, out _), $"Derived Users root must be hard-protected: {derivedUsersRoot}");

        // 2) Chat Msg directory WITHOUT trailing backslash
        Assert(PathGuard.IsProtectedChatData(@"C:\Users\me\Documents\WeChat Files\wxid_1\Msg"),
            "WeChat \\Msg path without trailing backslash MUST be protected");
        Assert(PathGuard.IsProtectedChatData(@"C:\Users\me\Documents\WeChat Files\wxid_1\Msg\"),
            "WeChat \\Msg\\ path with trailing backslash MUST be protected");
        Assert(!PathGuard.IsProtectedChatData(@"C:\Users\me\Documents\WeChat Files\wxid_1\CacheMsg"),
            "Unrelated folder ending in CacheMsg should not be falsely matched as \\Msg");

        // 2b) [QA R2-1] Win32 extended-length & device prefixes (\\?\, \\.\, \\?\UNC\, \\.\UNC\) must NEVER bypass guardrails
        var winDir = PathGuard.Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var winSystem32 = Path.Combine(winDir, "System32");
        var winTemp = Path.Combine(winDir, "Temp");
        var userTemp = PathGuard.Normalize(Path.GetTempPath());

        Assert(string.Equals(PathGuard.Normalize(@"\\?\" + winSystem32), winSystem32, StringComparison.OrdinalIgnoreCase),
            "Normalize must strip \\\\?\\ prefix from drive paths");
        Assert(string.Equals(PathGuard.Normalize(@"\\?\C:\"), @"C:\", StringComparison.OrdinalIgnoreCase),
            "Normalize must preserve drive root C:\\ after stripping \\\\?\\");
        Assert(string.Equals(PathGuard.Normalize(@"\\?\UNC\server\share\dir\"), @"\\server\share\dir", StringComparison.OrdinalIgnoreCase),
            "Normalize must rewrite \\\\?\\UNC\\ to standard \\\\server\\share");
        Assert(string.Equals(PathGuard.Normalize(@"\\.\UNC\server\share\dir"), @"\\server\share\dir", StringComparison.OrdinalIgnoreCase),
            "Normalize must rewrite \\\\.\\UNC\\ to standard \\\\server\\share");

        Assert(PathGuard.IsHardProtected(@"\\?\" + winSystem32, out _), @"\\?\C:\Windows\System32 must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"\\?\" + winTemp + @"\..\System32", out _), @"\\?\...\Temp\..\System32 traversal must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"\\.\D:\$Recycle.Bin", out _), @"\\.\D:\$Recycle.Bin must be hard-protected");
        Assert(PathGuard.IsHardProtected(@"\\?\D:\System Volume Information", out _), @"\\?\D:\System Volume Information must be hard-protected");
        Assert(PathGuard.IsProtectedCacheRootSelf(@"\\?\" + winTemp, out _), @"\\?\C:\Windows\Temp must be flagged as protected cache root");
        Assert(PathGuard.IsProtectedCacheRootSelf(@"\\?\" + userTemp, out _), @"\\?\%TEMP% must be flagged as protected cache root");
        Assert(!PathGuard.IsSafeToRelocate(@"\\?\" + winSystem32, @"D:\Moved", isolatedStore.BaseDirectory, out _),
            @"\\?\C:\Windows\System32 must be rejected by IsSafeToRelocate");
        Assert(PathGuard.IsProtectedChatData(@"\\?\C:\Users\me\Documents\WeChat Files\wxid_1\Msg"),
            @"\\?\...\WeChat Files\wxid_1\Msg must be protected by IsProtectedChatData");

        var prefSysMove = q.MoveToQuarantine(@"\\?\" + winSystem32, "QA2-R2", "attempt-prefixed-system32", out var prefSysErr);
        Assert(prefSysMove is null && !string.IsNullOrWhiteSpace(prefSysErr) && prefSysErr.Contains("安全护栏", StringComparison.Ordinal),
            $"MoveToQuarantine must reject \\\\?\\System32, got err={prefSysErr}");

        var prefWinTempMove = q.MoveToQuarantine(@"\\?\" + winTemp, "QA2-R2", "attempt-prefixed-wintemp", out var prefWinTempErr);
        Assert(prefWinTempMove is null && !string.IsNullOrWhiteSpace(prefWinTempErr) && prefWinTempErr.Contains("安全护栏", StringComparison.Ordinal),
            $"MoveToQuarantine must reject \\\\?\\Windows\\Temp, got err={prefWinTempErr}");

        var prefUserTempMove = q.MoveToQuarantine(@"\\?\" + userTemp, "QA2-R2", "attempt-prefixed-usertemp", out var prefUserTempErr);
        Assert(prefUserTempMove is null && !string.IsNullOrWhiteSpace(prefUserTempErr) && prefUserTempErr.Contains("安全护栏", StringComparison.Ordinal),
            $"MoveToQuarantine must reject \\\\?\\%TEMP%, got err={prefUserTempErr}");

        // 3) Allowed cache roots (C:\Windows\Temp and %TEMP%) themselves blocked from MoveToQuarantine,
        //    while RuleCleaner still scans %TEMP% and cleans children inside it!
        Assert(PathGuard.IsProtectedCacheRootSelf(winTemp, out _), "C:\\Windows\\Temp self must be flagged as protected cache root");
        Assert(PathGuard.IsProtectedCacheRootSelf(userTemp, out _), "%TEMP% self must be flagged as protected cache root");
        Assert(!PathGuard.IsProtectedCacheRootSelf(Path.Combine(userTemp, "child.tmp"), out _), "Child of %TEMP% must be cleanable");

        var winTempMove = q.MoveToQuarantine(winTemp, "QA2", "attempt-move-wintemp-root", out var winTempErr);
        Assert(winTempMove is null && !string.IsNullOrWhiteSpace(winTempErr) && winTempErr.Contains("安全护栏", StringComparison.Ordinal),
            $"MoveToQuarantine must reject C:\\Windows\\Temp root, got err={winTempErr}");

        var userTempMove = q.MoveToQuarantine(userTemp, "QA2", "attempt-move-usertemp-root", out var userTempErr);
        Assert(userTempMove is null && !string.IsNullOrWhiteSpace(userTempErr) && userTempErr.Contains("安全护栏", StringComparison.Ordinal),
            $"MoveToQuarantine must reject %TEMP% root, got err={userTempErr}");

        // Create dedicated test file, subdir, AND a same-volume temporary AppDataStore inside %TEMP%
        // so QuarantineService uses the local temp vault instead of creating C:\.DiskCat_Quarantine when tests run on another drive!
        var tag = Guid.NewGuid().ToString("N")[..8];
        var tempStoreDir = Path.Combine(userTemp, $"diskcat_qa2_store_{tag}");
        var tempTestFile = Path.Combine(userTemp, $"diskcat_qa2_{tag}.tmp");
        var tempTestSubDir = Path.Combine(userTemp, $"diskcat_qa2_dir_{tag}");
        var tempNestedFile = Path.Combine(tempTestSubDir, "nested.cache");
        QuarantineService? tempQ = null;
        try
        {
            var tempStore = new AppDataStore(tempStoreDir);
            tempQ = new QuarantineService(tempStore);
            var tempCleaner = new RuleCleanerService(tempStore, tempQ);

            Directory.CreateDirectory(tempTestSubDir);
            File.WriteAllBytes(tempTestFile, new byte[2048]);
            File.WriteAllBytes(tempNestedFile, new byte[1024]);

            // 3a) Verify RuleCleaner can still SCAN the %TEMP% root rule itself (read-only!)
            tempStore.SaveRules(
            [
                new CleanupRule
                {
                    Id = "qa2-scan-temp-root",
                    Name = "只读扫描 %TEMP% 根目录规则",
                    Group = "测试",
                    Category = RuleCategory.SystemJunk,
                    Risk = RiskLevel.Safe,
                    PathPatterns = [@"%TEMP%"],
                    CleanContentsOnly = true,
                    DefaultSelected = true,
                    Enabled = true
                }
            ]);
            var tempRootMatches = await tempCleaner.ScanRulesAsync([RuleCategory.SystemJunk]);
            Assert(tempRootMatches.Count == 1 &&
                   tempRootMatches[0].MatchedPaths.Any(p => string.Equals(PathGuard.Normalize(p), userTemp, StringComparison.OrdinalIgnoreCase)) &&
                   tempRootMatches[0].TotalBytes >= 3072,
                $"RuleCleaner failed to scan %TEMP% rule: Matched={tempRootMatches.FirstOrDefault()?.MatchedPaths.Count}, Bytes={tempRootMatches.FirstOrDefault()?.TotalBytes}");

            // 3b) Verify RuleCleaner can CLEAN child items inside %TEMP% without disturbing %TEMP% itself
            tempStore.SaveRules(
            [
                new CleanupRule
                {
                    Id = "qa2-clean-temp-children",
                    Name = "清理 %TEMP% 专属测试子项",
                    Group = "测试",
                    Category = RuleCategory.SystemJunk,
                    Risk = RiskLevel.Safe,
                    PathPatterns = [tempTestFile, tempTestSubDir],
                    CleanContentsOnly = true,
                    DefaultSelected = true,
                    Enabled = true
                }
            ]);
            var childMatches = await tempCleaner.ScanRulesAsync([RuleCategory.SystemJunk]);
            Assert(childMatches.Count == 1 && childMatches[0].TotalBytes == 3072,
                $"Expected 3072 bytes for %TEMP% test children, got {childMatches.FirstOrDefault()?.TotalBytes}");

            var cleanRes = await tempCleaner.CleanSelectedRulesAsync(childMatches);
            Assert(cleanRes.SucceededCount >= 2 && cleanRes.SkippedCount == 0,
                $"RuleCleaner should clean children under %TEMP%, got Succeeded={cleanRes.SucceededCount}, Skipped={cleanRes.SkippedCount}");
            Assert(Directory.Exists(userTemp), "%TEMP% root directory MUST remain intact!");
            Assert(!File.Exists(tempTestFile), "Test file under %TEMP% should be quarantined");
            Assert(Directory.Exists(tempTestSubDir) && !File.Exists(tempNestedFile),
                "CleanContentsOnly test subdir under %TEMP% should be emptied while keeping folder");
        }
        finally
        {
            // Clean up all temporary test entries, files, and the same-volume temporary store inside %TEMP%
            if (tempQ is not null)
            {
                var allEntries = tempQ.GetAllEntries();
                if (allEntries.Count > 0)
                    tempQ.PurgeEntries(allEntries.Select(e => e.Id));
            }
            try { if (File.Exists(tempTestFile)) File.Delete(tempTestFile); } catch { }
            try { if (Directory.Exists(tempTestSubDir)) QuarantineService.SafeDeleteDirectoryNoFollow(tempTestSubDir); } catch { }
            try { if (Directory.Exists(tempStoreDir)) QuarantineService.SafeDeleteDirectoryNoFollow(tempStoreDir); } catch { }
        }
    }

    private static async Task TestJunctionMoverRejectsNestedReparsePoints(string sandbox, JunctionMoverService mover)
    {
        var caseRoot = Path.Combine(sandbox, "qa3_nested_junction");
        var srcDir = Path.Combine(caseRoot, "src", "AppWithNestedLink");
        var nestedSub = Path.Combine(srcDir, "plugins");
        var externalTarget = Path.Combine(caseRoot, "external_shared");
        var dstParent = Path.Combine(caseRoot, "dst");
        Directory.CreateDirectory(nestedSub);
        Directory.CreateDirectory(externalTarget);
        Directory.CreateDirectory(dstParent);

        var keepFile = Path.Combine(srcDir, "app.dat");
        var extFile = Path.Combine(externalTarget, "shared_lib.bin");
        File.WriteAllText(keepFile, "important-app-data");
        File.WriteAllText(extFile, "important-external-data");

        var nestedJunction = Path.Combine(nestedSub, "linked_plugin");
        Win32Native.CreateJunction(nestedJunction, externalTarget);

        try
        {
            // 1) MoveWithJunctionAsync MUST abort at Step 1 when source contains a nested junction
            bool blockedMove = false;
            string? moveErr = null;
            try
            {
                await mover.MoveWithJunctionAsync(srcDir, dstParent);
            }
            catch (InvalidOperationException ex)
            {
                blockedMove = true;
                moveErr = ex.Message;
            }
            Assert(blockedMove, "MoveWithJunctionAsync MUST throw InvalidOperationException for nested NTFS Junction");
            Assert(moveErr is not null && moveErr.Contains("linked_plugin", StringComparison.OrdinalIgnoreCase),
                $"Error message must identify the offending nested link path, got: {moveErr}");
            Assert(!Win32Native.IsReparsePoint(srcDir) && Directory.Exists(srcDir),
                "Source directory must remain completely untouched after Step 1 abort");
            Assert(File.ReadAllText(keepFile) == "important-app-data" && File.ReadAllText(extFile) == "important-external-data",
                "Source and external files must remain intact");
            Assert(!Directory.Exists(Path.Combine(dstParent, "AppWithNestedLink")),
                "No target copy directory should be created when Step 1 preflight fails");

            // Remove nested link, complete a clean move, then plant a nested link inside TargetPath and verify MoveBackAsync also blocks it
            Win32Native.DeleteJunctionStubOnly(nestedJunction);
            var moved = await mover.MoveWithJunctionAsync(srcDir, dstParent);
            Assert(Win32Native.IsReparsePoint(srcDir), "Clean move should succeed once nested link is removed");

            var targetNestedLink = Path.Combine(moved.TargetPath, "plugins", "runtime_link");
            Win32Native.CreateJunction(targetNestedLink, externalTarget);
            try
            {
                bool blockedMoveBack = false;
                string? backErr = null;
                try
                {
                    await mover.MoveBackAsync(moved.Id);
                }
                catch (InvalidOperationException ex)
                {
                    blockedMoveBack = true;
                    backErr = ex.Message;
                }
                Assert(blockedMoveBack, "MoveBackAsync MUST throw InvalidOperationException when TargetPath contains nested Junction");
                Assert(backErr is not null && backErr.Contains("runtime_link", StringComparison.OrdinalIgnoreCase),
                    $"MoveBack error must identify offending nested link, got: {backErr}");
                Assert(Win32Native.IsReparsePoint(srcDir), "Original junction must stay intact when MoveBack aborts at Step 1");
            }
            finally
            {
                if (Win32Native.IsReparsePoint(targetNestedLink))
                    Win32Native.DeleteJunctionStubOnly(targetNestedLink);
            }

            // Finish clean MoveBack so sandbox tears down cleanly
            await mover.MoveBackAsync(moved.Id);
            Assert(!Win32Native.IsReparsePoint(srcDir) && File.ReadAllText(keepFile) == "important-app-data",
                "Clean MoveBack after removing nested link should succeed");
        }
        finally
        {
            if (Win32Native.IsReparsePoint(nestedJunction))
                Win32Native.DeleteJunctionStubOnly(nestedJunction);
        }
    }

    private static void TestCrossVolumeRestoreCleansPartialOnIoError(string sandbox)
    {
        var caseRoot = Path.Combine(sandbox, "qa4_cross_restore_cleanup");
        var isolatedStore = new AppDataStore(Path.Combine(caseRoot, "_appdata"));
        var q = new QuarantineService(isolatedStore);

        var workDir = Path.Combine(caseRoot, "work");
        var origDir = Path.Combine(workDir, "multi_file_folder");
        Directory.CreateDirectory(origDir);

        var fileA = Path.Combine(origDir, "01_first_ok.bin");
        var fileB = Path.Combine(origDir, "02_second_locked.bin");
        File.WriteAllBytes(fileA, new byte[4096]);
        File.WriteAllBytes(fileB, new byte[4096]);

        var entry = q.MoveToQuarantine(origDir, "QA4", "cross-vol-restore-test", out var err);
        Assert(entry is not null, $"MoveToQuarantine failed: {err}");
        Assert(!Directory.Exists(origDir), "Source dir should be moved into vault");

        // Hold an exclusive lock on the second file inside the vault so cross-volume CopyDirectorySafe
        // copies 01_first_ok.bin into origDir, then throws IOException on 02_second_locked.bin!
        var vaultLockedFile = Path.Combine(entry!.QuarantinePath, "02_second_locked.bin");
        using (var _ = new FileStream(vaultLockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failSummary = q.RestoreEntriesCore([entry.Id], forceCrossVolume: true);
            Assert(failSummary.SucceededCount == 0 && failSummary.SkippedCount == 1 && !failSummary.WasCancelled,
                $"Expected failed cross-volume restore, got Succeeded={failSummary.SucceededCount}, Skipped={failSummary.SkippedCount}");
        }

        // Verify ZERO partial files or empty directory remain at target path!
        Assert(!Directory.Exists(origDir) && !File.Exists(fileA),
            $"Partial cross-volume restore target was NOT cleaned up on IOException: {origDir}");
        Assert(q.GetAllEntries().Any(e => e.Id == entry.Id),
            "Failed restore entry must remain in quarantine manifest");

        // After unlocking, cross-volume restore must succeed cleanly
        var okSummary = q.RestoreEntriesCore([entry.Id], forceCrossVolume: true);
        Assert(okSummary.SucceededCount == 1 && File.Exists(fileA) && File.Exists(fileB),
            "Unlocked cross-volume restore should succeed with all files intact");
    }

    private static void TestWslCompactScriptEscaping()
    {
        var trickyPath = @"C:\Users\O'Brien\$env_test\AppData\Local\Docker\wsl\data\ext4.vhdx";
        var script = RuleCleanerService.BuildWslCompactScript(trickyPath);

        Assert(script.Contains("@'\r\n", StringComparison.Ordinal) || script.Contains("@'\n", StringComparison.Ordinal),
            "Script must use single-quoted PowerShell here-string @'");
        Assert(script.Contains("'@ | diskpart", StringComparison.Ordinal),
            "Script must close single-quoted here-string with '@ | diskpart");
        Assert(!script.Contains("@\"", StringComparison.Ordinal),
            "Script must NOT use double-quoted here-string @\"");
        Assert(script.Contains($"select vdisk file=\"{trickyPath}\"", StringComparison.Ordinal),
            "Path inside single-quoted here-string must preserve literal ' and $ without doubling quotes");

        // Extract the exact @' ... '@ here-string and evaluate it with real powershell.exe
        int start = script.IndexOf("@'", StringComparison.Ordinal);
        int end = script.IndexOf("'@", start + 2, StringComparison.Ordinal);
        Assert(start >= 0 && end > start, "Could not locate @'...'@ block in generated script");
        var hereStringExpr = script.Substring(start, (end + 2) - start);
        var psCommand = $"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\r\n$out = {hereStringExpr}\r\nWrite-Output $out";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommand));

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        });
        Assert(proc is not null, "Failed to start powershell.exe for here-string verification");
        var stdout = proc!.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        Assert(proc.WaitForExit(15_000) && proc.ExitCode == 0,
            $"powershell.exe failed evaluating generated here-string (exit={proc.ExitCode}): {stderr}");

        var expectedLine = $"select vdisk file=\"{trickyPath}\"";
        Assert(stdout.Contains(expectedLine, StringComparison.Ordinal),
            $"PowerShell evaluated output did not match exact original path!\nExpected line: {expectedLine}\nActual stdout:\n{stdout}");
    }

    private static void TestStorageCorruptFallbackAndAuditLineTolerance(string sandbox)
    {
        var caseRoot = Path.Combine(sandbox, "qa6_storage_tolerance");
        var isolatedStore = new AppDataStore(Path.Combine(caseRoot, "_appdata"));

        // 1) Corrupt rules.json must be backed up to rules.json.corrupt.<timestamp> before fallback + audit warning
        const string corruptPayload = "{ \"broken\": [1, 2, ";
        File.WriteAllText(isolatedStore.RulesFilePath, corruptPayload, Encoding.UTF8);

        var rules = isolatedStore.LoadRules();
        Assert(rules.Count > 0, "LoadRules must fall back to non-empty default rules on corruption");

        var backups = Directory.GetFiles(isolatedStore.BaseDirectory, "rules.json.corrupt.*");
        Assert(backups.Length == 1, $"Expected exactly 1 rules.json.corrupt.* backup file, got {backups.Length}");
        Assert(File.ReadAllText(backups[0], Encoding.UTF8) == corruptPayload,
            "Backup file must preserve the exact original corrupt rules.json content");

        var warningLogs = isolatedStore.LoadAuditLogs(20);
        Assert(warningLogs.Any(l => l.Action == "RulesCorruptFallback" && l.Result == "Warning"),
            "LoadRules corrupt fallback must append a Warning audit log entry");

        // 2) Corrupt lines in the middle AND at the tail of audit.ndjson must only skip bad lines, preserving all valid records
        isolatedStore.AppendAuditLog(new AuditLogEntry
        {
            Action = "ValidBefore",
            Module = "QA6",
            TargetPath = @"C:\test\before.tmp",
            Result = "Success",
            Detail = "entry-1"
        });
        File.AppendAllText(isolatedStore.AuditLogPath, "{not-valid-json-middle-line\n", Encoding.UTF8);
        isolatedStore.AppendAuditLog(new AuditLogEntry
        {
            Action = "ValidAfter",
            Module = "QA6",
            TargetPath = @"C:\test\after.tmp",
            Result = "Success",
            Detail = "entry-2"
        });
        // Insert truncated corrupt tail line (previously broke Reverse() iteration on line 1!)
        File.AppendAllText(isolatedStore.AuditLogPath, "{\"Action\":\"TruncatedTail\"", Encoding.UTF8);

        var loadedLogs = isolatedStore.LoadAuditLogs(50);
        Assert(loadedLogs.Any(l => l.Action == "ValidAfter" && l.Detail == "entry-2"),
            "LoadAuditLogs must survive trailing corrupt line and return ValidAfter");
        Assert(loadedLogs.Any(l => l.Action == "ValidBefore" && l.Detail == "entry-1"),
            "LoadAuditLogs must survive middle corrupt line and return ValidBefore");
        Assert(loadedLogs.Any(l => l.Action == "RulesCorruptFallback"),
            "LoadAuditLogs must still include earlier RulesCorruptFallback record");
    }

    private static async Task TestRulePathCountsAndExplorerResolve(string sandbox)
    {
        var caseRoot = Path.Combine(sandbox, "v11_ux_paths_and_explorer");
        var isolatedStore = new AppDataStore(Path.Combine(caseRoot, "_appdata"));
        var q = new QuarantineService(isolatedStore);
        var cleaner = new RuleCleanerService(isolatedStore, q);

        // --- Part 1: RuleScanMatch.PathItemCounts across multiple directories, single file, exclusions, protected chat db & NTFS junction ---
        var ruleRoot = Path.Combine(caseRoot, "rules_area");
        var dirA = Path.Combine(ruleRoot, "Cache Alpha");
        var dirASub = Path.Combine(dirA, "sub");
        var dirAChatMsg = Path.Combine(dirA, "Msg");
        var dirB = Path.Combine(ruleRoot, "Cache Beta");
        var dirBNested = Path.Combine(dirB, "nested");
        var dirOnlyExcluded = Path.Combine(ruleRoot, "Cache OnlyExcluded");
        var externalLinkedTarget = Path.Combine(caseRoot, "external_linked_cache");
        Directory.CreateDirectory(dirASub);
        Directory.CreateDirectory(dirAChatMsg);
        Directory.CreateDirectory(dirBNested);
        Directory.CreateDirectory(dirOnlyExcluded);
        Directory.CreateDirectory(externalLinkedTarget);

        // dirA: 2 valid files (3,000B) + excluded .db + protected chat db + NTFS Junction to external dir (3 files)
        File.WriteAllBytes(Path.Combine(dirA, "a1.tmp"), new byte[1_000]);
        File.WriteAllBytes(Path.Combine(dirASub, "a2.tmp"), new byte[2_000]);
        File.WriteAllBytes(Path.Combine(dirA, "keep.db"), new byte[5_000]);
        File.WriteAllBytes(Path.Combine(dirAChatMsg, "MicroMsg.db"), new byte[6_000]);
        File.WriteAllBytes(Path.Combine(externalLinkedTarget, "ext1.tmp"), new byte[3_000]);
        File.WriteAllBytes(Path.Combine(externalLinkedTarget, "ext2.tmp"), new byte[3_000]);
        File.WriteAllBytes(Path.Combine(externalLinkedTarget, "ext3.tmp"), new byte[3_000]);

        var junctionInDirA = Path.Combine(dirA, "linked_ext");
        Win32Native.CreateJunction(junctionInDirA, externalLinkedTarget);

        try
        {
            // dirB: 3 valid files (2,000B)
            File.WriteAllBytes(Path.Combine(dirB, "b1.log"), new byte[500]);
            File.WriteAllBytes(Path.Combine(dirB, "b2.log"), new byte[700]);
            File.WriteAllBytes(Path.Combine(dirBNested, "b3.log"), new byte[800]);

            // dirOnlyExcluded: only excluded .db file -> must not be listed
            File.WriteAllBytes(Path.Combine(dirOnlyExcluded, "only.db"), new byte[4_096]);

            // singleFile: 1 valid file (1,234B)
            var singleFile = Path.Combine(ruleRoot, "single_orphan.tmp");
            File.WriteAllBytes(singleFile, new byte[1_234]);

            isolatedStore.SaveRules(
            [
                new CleanupRule
                {
                    Id = "v11-path-counts",
                    Name = "多目录与单文件逐路径计数测试",
                    Group = "测试",
                    Category = RuleCategory.SystemJunk,
                    Risk = RiskLevel.Safe,
                    PathPatterns = [Path.Combine(ruleRoot, "Cache *"), singleFile],
                    ExcludeSubstrings = [".db"],
                    CleanContentsOnly = true,
                    DefaultSelected = true,
                    Enabled = true
                }
            ]);

            var matches = await cleaner.ScanRulesAsync([RuleCategory.SystemJunk]);
            Assert(matches.Count == 1, $"Expected 1 matched rule, got {matches.Count}");
            var m = matches[0];

            var normA = PathGuard.Normalize(dirA);
            var normB = PathGuard.Normalize(dirB);
            var normExcluded = PathGuard.Normalize(dirOnlyExcluded);
            var normSingle = PathGuard.Normalize(singleFile);

            Assert(m.MatchedPaths.Count == 3, $"Expected 3 matched paths (dirA, dirB, singleFile), got {m.MatchedPaths.Count}");
            Assert(m.PathItemCounts.Count == 3, $"Expected 3 PathItemCounts entries, got {m.PathItemCounts.Count}");
            Assert(!m.PathItemCounts.ContainsKey(normExcluded), "Directory with only excluded files must not appear in PathItemCounts");

            Assert(m.PathItemCounts.TryGetValue(normA, out var countA) && countA == 2,
                $"Expected dirA count=2 (excluding .db, Msg\\MicroMsg.db & junction), got {countA}");
            Assert(m.PathSizes.TryGetValue(normA, out var sizeA) && sizeA == 3_000,
                $"Expected dirA size=3000, got {sizeA}");

            Assert(m.PathItemCounts.TryGetValue(normB, out var countB) && countB == 3,
                $"Expected dirB count=3, got {countB}");
            Assert(m.PathSizes.TryGetValue(normB, out var sizeB) && sizeB == 2_000,
                $"Expected dirB size=2000, got {sizeB}");

            Assert(m.PathItemCounts.TryGetValue(normSingle, out var countSingle) && countSingle == 1,
                $"Expected singleFile count=1, got {countSingle}");
            Assert(m.PathSizes.TryGetValue(normSingle, out var sizeSingle) && sizeSingle == 1_234,
                $"Expected singleFile size=1234, got {sizeSingle}");

            Assert(m.PathItemCounts.Values.Sum() == m.ItemCount && m.ItemCount == 6,
                $"Sum of PathItemCounts ({m.PathItemCounts.Values.Sum()}) must equal ItemCount ({m.ItemCount}) == 6");
            Assert(m.PathSizes.Values.Sum() == m.TotalBytes && m.TotalBytes == 6_234,
                $"Sum of PathSizes ({m.PathSizes.Values.Sum()}) must equal TotalBytes ({m.TotalBytes}) == 6234");
        }
        finally
        {
            if (Win32Native.IsReparsePoint(junctionInDirA))
                Win32Native.DeleteJunctionStubOnly(junctionInDirA);
        }

        // --- Part 2: Win32Native.ResolveExplorerTarget (headless, with Chinese & space paths) ---
        var cnDir = Path.Combine(caseRoot, "中文 目录 空格测试", "子目录 A");
        Directory.CreateDirectory(cnDir);
        var cnFile = Path.Combine(cnDir, "测试 文件 01.txt");
        File.WriteAllText(cnFile, "explorer-resolve-demo", Encoding.UTF8);

        var normCnDir = PathGuard.Normalize(cnDir);
        var normCnFile = PathGuard.Normalize(cnFile);

        // 1) Existing file -> OpenedTarget + SelectTarget == true
        var rFile = Win32Native.ResolveExplorerTarget(cnFile, fallbackToExistingAncestor: false);
        Assert(rFile.Status == ExplorerLocateStatus.OpenedTarget &&
               rFile.SelectTarget &&
               string.Equals(rFile.ResolvedPath, normCnFile, StringComparison.OrdinalIgnoreCase),
            $"Existing file resolution mismatch: Status={rFile.Status}, Path={rFile.ResolvedPath}, Select={rFile.SelectTarget}");

        var rFileFallback = Win32Native.ResolveExplorerTarget(cnFile, fallbackToExistingAncestor: true);
        Assert(rFileFallback.Status == ExplorerLocateStatus.OpenedTarget &&
               rFileFallback.SelectTarget &&
               string.Equals(rFileFallback.ResolvedPath, normCnFile, StringComparison.OrdinalIgnoreCase),
            $"Existing file resolution with fallback=true mismatch: Status={rFileFallback.Status}");

        // 2) Existing directory -> OpenedTarget + SelectTarget == false
        var rDir = Win32Native.ResolveExplorerTarget(cnDir, fallbackToExistingAncestor: false);
        Assert(rDir.Status == ExplorerLocateStatus.OpenedTarget &&
               !rDir.SelectTarget &&
               string.Equals(rDir.ResolvedPath, normCnDir, StringComparison.OrdinalIgnoreCase),
            $"Existing directory resolution mismatch: Status={rDir.Status}, Path={rDir.ResolvedPath}, Select={rDir.SelectTarget}");

        // 3) Quarantined (moved away) original path + multi-level missing subdir with fallback=true -> OpenedAncestor
        var qEntry = q.MoveToQuarantine(cnFile, "UnitTest", "模拟隔离区定位", out var qErr);
        Assert(qEntry is not null, $"MoveToQuarantine for explorer test failed: {qErr}");
        Assert(!File.Exists(cnFile), "Original file should have been moved to quarantine");

        var rVaultEntity = Win32Native.ResolveExplorerTarget(qEntry!.QuarantinePath, fallbackToExistingAncestor: false);
        Assert(rVaultEntity.Status == ExplorerLocateStatus.OpenedTarget &&
               rVaultEntity.SelectTarget &&
               string.Equals(rVaultEntity.ResolvedPath, PathGuard.Normalize(qEntry.QuarantinePath), StringComparison.OrdinalIgnoreCase),
            $"Quarantine entity resolution mismatch: Status={rVaultEntity.Status}, Path={rVaultEntity.ResolvedPath}");

        var rOrigFallback = Win32Native.ResolveExplorerTarget(qEntry.OriginalPath, fallbackToExistingAncestor: true);
        Assert(rOrigFallback.Status == ExplorerLocateStatus.OpenedAncestor &&
               !rOrigFallback.SelectTarget &&
               string.Equals(rOrigFallback.ResolvedPath, normCnDir, StringComparison.OrdinalIgnoreCase),
            $"Quarantined original path ancestor fallback mismatch: Status={rOrigFallback.Status}, Path={rOrigFallback.ResolvedPath}");

        var deepMissing = Path.Combine(cnDir, "已删除 子目录", "第二层 目录", "丢失 文件.log");
        var rDeepFallback = Win32Native.ResolveExplorerTarget(deepMissing, fallbackToExistingAncestor: true);
        Assert(rDeepFallback.Status == ExplorerLocateStatus.OpenedAncestor &&
               !rDeepFallback.SelectTarget &&
               string.Equals(rDeepFallback.ResolvedPath, normCnDir, StringComparison.OrdinalIgnoreCase),
            $"Multi-level missing ancestor fallback mismatch: Status={rDeepFallback.Status}, Path={rDeepFallback.ResolvedPath}");

        // 4) Missing path with fallback=false AND non-existent drive letter with fallback=true -> NotFound
        var rMissingNoFallback = Win32Native.ResolveExplorerTarget(qEntry.OriginalPath, fallbackToExistingAncestor: false);
        Assert(rMissingNoFallback.Status == ExplorerLocateStatus.NotFound &&
               rMissingNoFallback.ResolvedPath is null &&
               !rMissingNoFallback.SelectTarget,
            $"Missing path with fallback=false must return NotFound, got Status={rMissingNoFallback.Status}, Path={rMissingNoFallback.ResolvedPath}");

        var existingDrives = new HashSet<char>(DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));
        char unusedDrive = Enumerable.Range('D', 'Z' - 'D' + 1)
            .Select(c => (char)c)
            .Reverse()
            .FirstOrDefault(c => !existingDrives.Contains(c));
        Assert(unusedDrive != '\0', "Could not find an unused drive letter for NotFound test");

        var ghostDrivePath = $@"{unusedDrive}:\不存在 目录\缺失 文件.txt";
        var rGhostDrive = Win32Native.ResolveExplorerTarget(ghostDrivePath, fallbackToExistingAncestor: true);
        Assert(rGhostDrive.Status == ExplorerLocateStatus.NotFound &&
               rGhostDrive.ResolvedPath is null &&
               !rGhostDrive.SelectTarget,
            $"Non-existent drive path must return NotFound, got Status={rGhostDrive.Status}, Path={rGhostDrive.ResolvedPath}");

        var rEmpty = Win32Native.ResolveExplorerTarget("   ", fallbackToExistingAncestor: true);
        Assert(rEmpty.Status == ExplorerLocateStatus.NotFound && rEmpty.ResolvedPath is null && !rEmpty.SelectTarget,
            $"Whitespace path must return NotFound, got Status={rEmpty.Status}");

        // 5) [QA R1 #2] Dangling NTFS Junction must be rejected as target and skipped during ancestor fallback
        var danglingTarget = Path.Combine(caseRoot, "dangling_target_dir");
        var danglingLink = Path.Combine(cnDir, "dangling_junction");
        Directory.CreateDirectory(danglingTarget);
        Win32Native.CreateJunction(danglingLink, danglingTarget);
        try
        {
            Directory.Delete(danglingTarget);
            Assert(Win32Native.IsReparsePoint(danglingLink), "Dangling junction stub should still exist as reparse point");

            var rDanglingDirect = Win32Native.ResolveExplorerTarget(danglingLink, fallbackToExistingAncestor: false);
            Assert(rDanglingDirect.Status == ExplorerLocateStatus.NotFound &&
                   rDanglingDirect.ResolvedPath is null &&
                   !rDanglingDirect.SelectTarget,
                $"Dangling junction with fallback=false must return NotFound, got Status={rDanglingDirect.Status}, Path={rDanglingDirect.ResolvedPath}");

            var rDanglingChildFallback = Win32Native.ResolveExplorerTarget(
                Path.Combine(danglingLink, "missing.txt"), fallbackToExistingAncestor: true);
            Assert(rDanglingChildFallback.Status == ExplorerLocateStatus.OpenedAncestor &&
                   !rDanglingChildFallback.SelectTarget &&
                   string.Equals(rDanglingChildFallback.ResolvedPath, normCnDir, StringComparison.OrdinalIgnoreCase),
                $"Dangling junction child fallback must skip broken junction and hit real parent {normCnDir}, got Status={rDanglingChildFallback.Status}, Path={rDanglingChildFallback.ResolvedPath}");

            var rDanglingSelfFallback = Win32Native.ResolveExplorerTarget(danglingLink, fallbackToExistingAncestor: true);
            Assert(rDanglingSelfFallback.Status == ExplorerLocateStatus.OpenedAncestor &&
                   !rDanglingSelfFallback.SelectTarget &&
                   string.Equals(rDanglingSelfFallback.ResolvedPath, normCnDir, StringComparison.OrdinalIgnoreCase),
                $"Dangling junction self fallback must skip broken junction and hit real parent {normCnDir}, got Status={rDanglingSelfFallback.Status}, Path={rDanglingSelfFallback.ResolvedPath}");
        }
        finally
        {
            if (Win32Native.IsReparsePoint(danglingLink))
                Win32Native.DeleteJunctionStubOnly(danglingLink);
            if (Directory.Exists(danglingTarget))
                Directory.Delete(danglingTarget, recursive: true);
        }

        // 6) [QA R1 #3] Real file with literal %USERNAME% in filename (no env-var re-expansion) & \\?\ prefix support
        var literalEnvFile = Path.Combine(cnDir, "cache_%USERNAME%_test.tmp");
        File.WriteAllText(literalEnvFile, "literal-env-token-file", Encoding.UTF8);
        var expectedLiteralEnvPath = Path.GetFullPath(literalEnvFile);

        var rLiteralEnv = Win32Native.ResolveExplorerTarget(literalEnvFile, fallbackToExistingAncestor: false);
        Assert(rLiteralEnv.Status == ExplorerLocateStatus.OpenedTarget &&
               rLiteralEnv.SelectTarget &&
               string.Equals(rLiteralEnv.ResolvedPath, expectedLiteralEnvPath, StringComparison.OrdinalIgnoreCase),
            $"Literal %USERNAME% filename resolution mismatch: Status={rLiteralEnv.Status}, Path={rLiteralEnv.ResolvedPath}, Select={rLiteralEnv.SelectTarget}");

        var rPrefixedLiteralEnv = Win32Native.ResolveExplorerTarget(@"\\?\" + literalEnvFile, fallbackToExistingAncestor: false);
        Assert(rPrefixedLiteralEnv.Status == ExplorerLocateStatus.OpenedTarget &&
               rPrefixedLiteralEnv.SelectTarget &&
               string.Equals(rPrefixedLiteralEnv.ResolvedPath, expectedLiteralEnvPath, StringComparison.OrdinalIgnoreCase),
            $"\\\\?\\ prefixed literal %USERNAME% filename resolution mismatch: Status={rPrefixedLiteralEnv.Status}, Path={rPrefixedLiteralEnv.ResolvedPath}");

        // 7) [QA R1 #3] Relative, drive-relative, and NUL-containing paths must return NotFound even with fallback=true
        string[] invalidOrUnrootedPaths =
        [
            "nonexistent_rel.txt",
            "C:nonexistent_rel.txt",
            "C:\\abc\0def"
        ];
        foreach (var badPath in invalidOrUnrootedPaths)
        {
            var rBad = Win32Native.ResolveExplorerTarget(badPath, fallbackToExistingAncestor: true);
            Assert(rBad.Status == ExplorerLocateStatus.NotFound &&
                   rBad.ResolvedPath is null &&
                   !rBad.SelectTarget,
                $"Unrooted/invalid path must return NotFound with fallback=true (input='{badPath.Replace("\0", "\\0")}'), got Status={rBad.Status}, Path={rBad.ResolvedPath}");
        }
    }

    private static string Sample(string path, int size = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private static CleanupRule ChatRule(string id) => DefaultRulesProvider.CreateDefaultRules().Single(r => r.Id == id);

    private static async Task TestChatResolution(string sandbox)
    {
        var root = Path.Combine(sandbox, "chat16");
        string At(string path) => Path.Combine(root, path);
        var store = new AppDataStore(At("app"));
        var q = new QuarantineService(store);
        int reads = 0;
        var sources = new ChatConfigSources(At("home"), At("文档"), At("public"), At("roaming"),
            () => { reads++; return At(@"回退\WeChat Files"); });
        var cleaner = new RuleCleanerService(store, q, sources);
        Task<List<RuleScanMatch>> Scan() => cleaner.ScanRulesAsync([RuleCategory.ChatAppCache]);
        var qq = ChatRule("chat-qq-cache");
        var wx = ChatRule("chat-wechat-cache");
        qq.Risk = wx.Risk = RiskLevel.Safe;
        qq.DefaultSelected = wx.DefaultSelected = true;
        var ini = Sample(At(@"public\Tencent\QQ\UserDataInfo.ini"));
        var qqRoot = At("自定义 QQ");
        string QqConfig(string path, int type = 2) => $"[UserDataSet]\r\nUserDataSavePathType={type}\r\nUserDataSavePath={path}";
        File.WriteAllBytes(ini, CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes(QqConfig(qqRoot)));
        Sample(At(@"自定义 QQ\123456\Image\C2C\file.bin"));
        Sample(At(@"自定义 QQ\777777\Image\Group2\pic.jpg"));
        Sample(At(@"自定义 QQ\shared\Image\C2C\keep.jpg"));
        Sample(At(@"自定义 QQ\123456\Image\C2C\nt_db\keep"));
        Sample(At(@"文档\Tencent Files\888888\nt_qq\nt_data\Pic\pic.jpg"));
        Sample(At(@"home\Documents\Tencent Files\888888\Image\C2C\pic.jpg"));
        Sample(At(@"roaming\Tencent\QQ\Temp\fixed.bin"));
        var oldIni = Sample(At(@"roaming\Tencent\WeChat\All Users\config\3ebffe94.ini"));
        File.WriteAllText(oldIni, At("微信 迁移"), Encoding.Unicode);
        Sample(At(@"微信 迁移\WeChat Files\wxid_1\FileStorage\Cache\legacy"));
        Sample(At(@"微信 迁移\WeChat Files\wxid_1\FileStorage\General\Data\legacy"));
        Sample(At(@"回退\WeChat Files\wxid_2\FileStorage\Temp\fallback"));
        var modernIni = Sample(At(@"roaming\Tencent\xwechat\config\path.ini"));
        File.WriteAllText(modernIni, At("迁移4"), Encoding.UTF8);
        var secondIni = Sample(At(@"roaming\Tencent\xwechat\config\second.ini"));
        File.WriteAllText(secondIni, At(@"迁移4\XWECHAT_FILES"));
        File.WriteAllText(Sample(At(@"roaming\Tencent\xwechat\config\bad.ini")), At(@"坏配置\..\坏配置"));
        File.WriteAllText(Sample(At(@"roaming\Tencent\xwechat\config\big.ini")), At(@"坏配置") + new string(' ', 17000));
        File.WriteAllText(Sample(At(@"roaming\Tencent\xwechat\config\sub\hidden.ini")), At(@"坏配置"));
        foreach (var prefix in new[] { "迁移4", "home", "文档", "坏配置" })
        {
            Directory.CreateDirectory(At(prefix + @"\xwechat_files\wxid_1\db_storage"));
            Sample(At(prefix + @"\xwechat_files\wxid_1\cache\abc"));
            Sample(At(prefix + @"\xwechat_files\wxid_1\temp\ok.tmp"));
            Sample(At(prefix + @"\xwechat_files\wxid_1\cache\excluded.db"));
            Sample(At(prefix + @"\xwechat_files\wxid_1\cache\attach\keep"));
            Sample(At(prefix + @"\xwechat_files\wxid_fake\cache\keep"));
        }
        var custom = Sample(At(@"custom\child\ok"));
        wx.PathPatterns.AddRange([At("custom"), At("CUSTOM"), custom]);
        store.SaveRules([qq, wx]);
        var before = File.ReadAllBytes(store.RulesFilePath);
        List<RuleScanMatch> rows;
        using (File.Open(oldIni, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            rows = await Scan();
        Assert(rows.Count == 2 && reads == 0, "Unique rows, valid ini must take priority over registry");
        foreach (var row in rows)
        {
            int expected = row.Rule.Id == qq.Id ? 5 : 9;
            Assert(row.ItemCount == expected && row.TotalBytes == expected * 10 &&
                row.PathSizes.Values.Sum() == row.TotalBytes && row.PathItemCounts.Values.Sum() == row.ItemCount &&
                row.MatchedPaths.Count == expected, $"Unexpected count for {row.Rule.Id}: {row.ItemCount}, {string.Join(", ", row.MatchedPaths)}");
            Assert(!row.IsSelected && !row.Rule.DefaultSelected && row.Rule.Risk >= RiskLevel.Moderate, "Derived paths auto-selected");
        }
        Assert(before.SequenceEqual(File.ReadAllBytes(store.RulesFilePath)), "Valid rules.json was changed");
        File.WriteAllText(secondIni, At("坏配置"));
        var conflicted = (await Scan()).Single(r => r.Rule.Id == wx.Id);
        Assert(conflicted.ItemCount == 7 && conflicted.MatchedPaths.All(p =>
            !p.StartsWith(At("迁移4")) && !p.StartsWith(At("坏配置"))) &&
            conflicted.MatchedPaths.Any(p => p.StartsWith(At("home"))) &&
            conflicted.MatchedPaths.Any(p => p.StartsWith(At("文档"))), "Conflicting WeChat 4 roots affected standard paths");
        File.WriteAllText(secondIni, At("迁移4"));
        File.WriteAllText(oldIni, "mYdOcUmEnT:");
        var standard = (await Scan()).Single(r => r.Rule.Id == wx.Id);
        Assert(reads == 0 && standard.MatchedPaths.All(p => !p.StartsWith(At("回退"))),
            "MyDocument: must not read stale registry settings");
        File.WriteAllText(oldIni, "D:");
        File.WriteAllText(ini, QqConfig(qqRoot, 1));
        wx.PathPatterns.RemoveAll(p => p.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase));
        store.SaveRules([wx, qq]);
        var again = await Scan();
        Assert(reads == 1 && again.Single(r => r.Rule.Id == wx.Id).ItemCount == 4 &&
            again.Single(r => r.Rule.Id == qq.Id).ItemCount == 3, "Removed templates or stale QQ roots still active");
        wx.PathPatterns.Add(@"%USERPROFILE%\Documents\WeChat Files\*\FileStorage\Temp");
        var newRoot = At(@"新目录\Tencent Files");
        Sample(Path.Combine(newRoot, @"1212\Image\C2C\extra"));
        Directory.CreateDirectory(At(@"新目录\2025"));
        File.WriteAllText(ini, QqConfig(At("新目录")));
        store.SaveRules([wx, qq]);
        again = await Scan();
        Assert(again.Single(r => r.Rule.Id == wx.Id).MatchedPaths.Any(p => p.StartsWith(At("回退"))) &&
            again.Single(r => r.Rule.Id == qq.Id).MatchedPaths.Any(p => p.StartsWith(newRoot)), "Fallback or named QQ root missed");
        Sample(At(@"新目录\1234\nt_qq\nt_data\Pic\other"));
        Assert((await cleaner.ScanRulesAsync([RuleCategory.ChatAppCache])).Single(r => r.Rule.Id == qq.Id)
            .MatchedPaths.All(p => !p.StartsWith(At("新目录"))), "Two genuine QQ layouts must remain ambiguous");
        int readsBeforeDisable = reads;
        File.WriteAllText(ini, QqConfig(qqRoot) + "\nUserDataSavePath=" + newRoot);
        wx.Enabled = false;
        store.SaveRules([qq, wx]);
        Assert((await Scan()).Single().ItemCount == 3 && reads == readsBeforeDisable, "Ambiguous or disabled config accepted");
        File.WriteAllText(ini, QqConfig(qqRoot));
        var copy = ChatRule(qq.Id);
        store.SaveRules([qq, copy]);
        Assert((await Scan()).All(m => m.MatchedPaths.All(p => !p.StartsWith(qqRoot))), "Duplicate IDs triggered derivation");
        copy.Id = "";
        qq.CleanContentsOnly = false;
        store.SaveRules([qq, copy]);
        Assert((await Scan()).All(m => m.MatchedPaths.All(p => !p.StartsWith(qqRoot))), "Custom rules triggered derivation");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder shortPath, uint capacity);

    private static void TestShortTempPattern()
    {
        // The system temp volume may support 8.3 names even when the workspace volume does not.
        var temp = Directory.CreateTempSubdirectory("DiskCat_LongTemp_");
        var sample = Path.Combine(temp.FullName, "probe.tmp");
        try
        {
            File.WriteAllText(sample, "short path rule");
            var buffer = new StringBuilder(32768);
            var length = GetShortPathNameW(temp.FullName, buffer, (uint)buffer.Capacity);
            Assert(length > 0 && length < buffer.Capacity, "Unable to query temporary directory short name");
            string shortTemp = buffer.ToString();
            if (Path.GetFileName(shortTemp).Equals(temp.Name, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("[SKIP] #17 TEMP volume did not assign an 8.3 alias");
                return;
            }
            Assert(!PathGuard.HasSafeChain(shortTemp), "A real 8.3 alias must fail the literal chain check");
            var matches = RuleCleanerService.ExpandPattern(Path.Combine(shortTemp, "*.tmp"));
            Assert(matches.Count == 1 && string.Equals(PathGuard.Normalize(sample), matches.Single(), StringComparison.OrdinalIgnoreCase),
                "Wildcard expansion must normalize the short TEMP prefix to the actual long path");
            Console.WriteLine("[INFO] #17 real TEMP short alias and wildcard verified");
        }
        finally
        {
            File.Delete(sample);
            temp.Delete();
        }
    }

    private static async Task TestChatProtection(string sandbox)
    {
        var root = Path.Combine(sandbox, "chat17");
        string At(string path) => Path.Combine(root, path);
        var store = new AppDataStore(At("app"));
        var q = new QuarantineService(store);
        var cleaner = new RuleCleanerService(store, q, new(At("profile"), At("docs"), At("common"), At("roam"), () => null));
        Assert(PathGuard.IsWeChatTemp("D:/xwechat_files/wxid_1/temp") &&
            PathGuard.IsWeChatTemp("D:/xwechat_files/wxid_1/temp/doc.tmp"), "Forward slash WeChat temp guard");
        var disguised = At(@"DB_STO~1.A~B\data");
        Assert(!PathGuard.TryLocalPath(disguised, out _) && !PathGuard.HasSafeChain(disguised, allowMissing: true),
            "A tilde in the extension must not mask the DOS alias in the stem");
        var notes = At("notes~1");
        var draft = Sample(Path.Combine(notes, "draft~1.tmp"));
        Sample(Path.Combine(notes, "copy.tmp"));
        Assert(PathGuard.HasSafeChain(notes) && PathGuard.HasSafeChain(draft.Replace('\\', '/'), directory: false),
            "A real long name containing ~1 must not be blocked");
        var duplicates = await new DuplicateFinderService(store).FindDuplicatesAsync(notes, 1);
        Assert(duplicates.Single().Files.Any(f => f.FullPath == draft), "Real ~1 name missing from duplicate results");
        foreach (var literal in new[] { draft, notes })
        {
            var entry = q.MoveToQuarantine(literal, "test", "literal long name", out var error);
            Assert(entry is not null && q.RestoreEntries([entry.Id]).SucceededCount == 1 && File.Exists(draft),
                $"Real long name failed quarantine round trip: {error}");
        }
        TestShortTempPattern();
        var ini = Sample(At(@"roam\Tencent\xwechat\config\save.ini"));
        File.WriteAllText(ini, At("data"));
        const string account = @"data\xwechat_files\wxid_demo";
        string Temp(string name) => At(account + @"\temp\" + name);
        var secret = Sample(At(account + @"\DB_Storage\sub\keep.bin"));
        Sample(At(account + @"\DB_Storage\sub\duplicate.bin"));
        var nested = Sample(At(@"parent\sub\db_storage\chat.bin"));
        var db = At(account + @"\DB_Storage");
        Assert(PathGuard.IsProtectedChatData(db) && PathGuard.IsProtectedChatData(db + "\\") &&
            PathGuard.IsProtectedChatData(@"\\?\" + secret) && PathGuard.IsProtectedChatData(@"\\.\" + db) &&
            !PathGuard.IsProtectedChatData(db + "_old"), "db_storage guard boundary");
        foreach (var invalid in new[] { "D:", @"D:relative", @"\\host\folder", @"\\?\C:\dir", @"C:\..\data",
                     @"C:\windows\*", @"C:\%USERNAME%", "C:\\a\0b", @"C:\a:stream", @"C:\a.\b", @"C:\DB_STO~1\data" })
            Assert(!PathGuard.TryLocalPath(invalid, out _), "Invalid path accepted: " + invalid);
        var kept = new[] { "locked.tmp", "inuse.tmp", "changed.tmp", "replace.tmp", "report.pdf.tmp", "chat.db-wal.tmp",
            "attach.tmp", "unknown", "new.tmp", @"attachment\ok.tmp" };
        foreach (var name in kept.Where(n => n != "new.tmp")) Sample(Temp(name));
        var good = Sample(Temp("safe_1.tmp"), 12);
        var safeSibling = Sample(At(account + @"\cache\sub\safe"));
        var hidden = Sample(At(account + @"\cache\sub\db_storage\secret"));
        var external = Sample(At(@"outside\nested\keep.bin"));
        Win32Native.CreateJunction(At(account + @"\cache\link"), At("outside"));
        Win32Native.CreateJunction(At(@"data\xwechat_files\other"), At(account));
        Win32Native.CreateJunction(At(@"alias"), At("data"));
        Assert(!PathGuard.HasSafeChain(At(@"alias\xwechat_files\wxid_demo\cache").Replace('\\', '/')),
            "Forward slash paths must still reject junction ancestors");
        File.WriteAllText(Sample(At(@"roam\Tencent\xwechat\config\unsafe.ini")), At("alias"));
        foreach (var path in new[] { secret, db, At("parent"), At(account), At(account + @"\cache"), At("data"), good,
                     At(account + @"\temp"), At(account + @"\cache\link\nested"), At(@"alias\xwechat_files\wxid_demo\cache") })
        {
            Assert(q.MoveToQuarantine(path, "test", "direct", out _, true) is null, "Direct bypass: " + path);
            Assert(q.MoveBatchToQuarantine([path], "test", "batch").SucceededCount == 0, "Batch bypass");
            Assert(q.TryAtomicQuarantineContentsOfDirectory(path, "test", "swap", 0, out _) is null, "Atomic bypass");
        }
        Assert(q.GetAllEntries().Count == 0 && (await new DuplicateFinderService(store).FindDuplicatesAsync(db, 1)).Count == 0,
            "Protected data leaked into manifest or duplicates");
        var mover = new JunctionMoverService(store, q, new TestVolumes().ForSandbox(store));
        foreach (var source in new[] { db, At("parent") })
        {
            try { await mover.MoveWithJunctionAsync(source, At("target")); throw new Exception("Moved protected directory"); }
            catch (InvalidOperationException ex) { Assert(ex.Message.Contains("保护"), "Unexpected mover guard error"); }
        }
        Assert(File.Exists(nested), "Nested database moved with its parent");
        Assert(!Directory.Exists(At("target")) && store.LoadMovedJunctions().Count == 0, "Mover wrote before rejection");
        store.SaveRules([ChatRule("chat-wechat-cache")]);
        using var locked = File.Open(Temp("locked.tmp"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var row = (await cleaner.ScanRulesAsync([RuleCategory.ChatAppCache])).Single();
        Assert(row.ItemCount == 5 && row.TotalBytes == 52 && row.MatchedPaths.Count == 2,
            $"Unexpected safe candidates: {row.ItemCount} / {row.TotalBytes}");
        using var inUse = File.Open(Temp("inuse.tmp"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.AppendAllText(Temp("changed.tmp"), "changed");
        var replaced = Temp("replace.tmp");
        var stamp = File.GetLastWriteTimeUtc(replaced);
        File.Move(replaced, At("old"));
        Sample(replaced);
        File.SetLastWriteTimeUtc(replaced, stamp);
        Sample(Temp("new.tmp"));
        File.WriteAllText(ini, At("after"));
        var late = Sample(At(@"after\xwechat_files\wxid_late\cache\new"));
        Directory.CreateDirectory(At(@"after\xwechat_files\wxid_late\db_storage"));
        row.IsSelected = true;
        var summary = await cleaner.CleanSelectedRulesAsync([row]);
        Assert(summary.SucceededCount == 2 && summary.SkippedCount == 4 && !File.Exists(good) && !File.Exists(safeSibling),
            $"Verified cleanup: {summary.SucceededCount} / {summary.SkippedCount} {string.Join(",", summary.Failures.Select(f => f.Reason))}");
        Assert(summary.Failures.Count == 4 && summary.Failures.All(f => !string.IsNullOrWhiteSpace(f.Reason)) &&
            summary.Failures.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(new[] { "new.tmp", "inuse.tmp", "changed.tmp", "replace.tmp" }.Select(Temp)),
            "New, in-use, modified and replaced temporary files must have matching failure details");
        Assert(kept.All(name => File.Exists(Temp(name))) && new[] { secret, hidden, external, late }.All(File.Exists)
            && File.ReadAllBytes(secret).SequenceEqual(new byte[10]), "Changed or protected content moved");
        var entries = q.GetAllEntries();
        Assert(entries.Count == 2 && q.RestoreEntries(entries.Select(e => e.Id)).SucceededCount == 2 &&
            File.Exists(good) && File.Exists(safeSibling) && q.GetAllEntries().Count == 0, "Verified restore failed");
        var updated = (await cleaner.ScanRulesAsync([RuleCategory.ChatAppCache])).Single();
        Assert(updated.ItemCount == 1 && updated.MatchedPaths.Single().StartsWith(At("after")), "Scan reused obsolete snapshot");
        var lateTemp = Sample(At(@"after\xwechat_files\wxid_late\temp\new.tmp"));
        var ignored = Sample(At(@"after\xwechat_files\wxid_late\temp\keep.pdf"));
        var unchanged = (await cleaner.ScanRulesAsync([RuleCategory.ChatAppCache])).Single();
        unchanged.IsSelected = true;
        var normal = await cleaner.CleanSelectedRulesAsync([unchanged]);
        Assert(normal.SucceededCount == 2 && normal.SkippedCount == 0 && normal.Failures.Count == 0 &&
            File.Exists(ignored) && !File.Exists(lateTemp), "Files ignored during scan must not generate warnings");
        Assert(q.RestoreEntries(q.GetAllEntries().Select(e => e.Id)).SucceededCount == 2, "Failed to restore cleanup samples");
        var secondTemp = Sample(At(@"after\xwechat_files\wxid_late\temp\second.tmp"));
        var orphaned = (await cleaner.ScanRulesAsync([RuleCategory.ChatAppCache])).Single();
        orphaned.IsSelected = true;
        Directory.Move(At(@"after\xwechat_files\wxid_late\db_storage"), At("missing-marker"));
        var skipped = await cleaner.CleanSelectedRulesAsync([orphaned]);
        Assert(skipped.SkippedCount == 3 && skipped.Failures.Count == 3 &&
            skipped.Failures.All(f => f.Reason.Contains("归属")) &&
            skipped.Failures.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals([lateTemp, secondTemp, Path.GetDirectoryName(late)!]) &&
            File.Exists(lateTemp) && File.Exists(secondTemp) && File.Exists(late) && q.GetAllEntries().Count == 0,
            "An account without its marker was still cleaned");

        var rollback = Sample(At(@"swap\cache.bin"));
        using var manifestLock = File.Open(store.QuarantineManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var failedSwap = await cleaner.CleanSelectedRulesAsync([new RuleScanMatch
        {
            Rule = new CleanupRule { Name = "manifest lock" }, MatchedPaths = [At("swap")], IsSelected = true
        }]);
        Assert(failedSwap.SkippedCount == 1 && failedSwap.SucceededCount == 0 && q.GetAllEntries().Count == 0 &&
            File.ReadAllBytes(rollback).SequenceEqual(new byte[10]), "Failed manifest update discarded the only copy");
    }

    private sealed class TestVolumes : IMoverVolumeProbe
    {
        internal Dictionary<string, MoverVolume> Volumes { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal bool SyntheticPaths { get; init; }
        public IEnumerable<string> Roots() => Volumes.Keys;
        public Guid? VolumeId(string root) => Volumes.GetValueOrDefault(root)?.Id;
        public MoverVolume Probe(string root) => Volumes.TryGetValue(root, out var info)
            ? info : throw new IOException("Probe failed");
        public bool IsSafeDirectory(string path, bool allowMissing) =>
            SyntheticPaths || PathGuard.HasSafeChain(path, allowMissing);

        internal static MoverVolume Fixed(long free = 1L << 30, string format = "NTFS") =>
            new(DriveType.Fixed, true, Guid.NewGuid(), format, free, StorageBus.Nvme, false, false);

        internal MoverTargetPolicy ForSandbox(AppDataStore store)
        {
            var drive = Path.GetPathRoot(store.BaseDirectory)!;
            Volumes[drive] = Fixed();
            return new MoverTargetPolicy(store, this, drive);
        }
    }

    private static async Task TestMoverPolicy(string sandbox)
    {
        // Non-owning placeholders exercise selection only. No device I/O or admin rights required.
        using var volumeHandle = new SafeFileHandle(new IntPtr(1), ownsHandle: false);
        using var diskHandle = new SafeFileHandle(new IntPtr(2), ownsHandle: false);
        using var invalid = new SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        Assert(Win32Native.SelectStorageHandle(volumeHandle, invalid, 5) == volumeHandle &&
            Win32Native.SelectStorageHandle(volumeHandle, diskHandle, 5) == diskHandle &&
            Win32Native.SelectStorageHandle(volumeHandle, invalid, 2) is null &&
            Win32Native.SelectStorageHandle(invalid, invalid, 5) is null,
            "Only a denied physical disk open may fall back to a valid volume handle");
        var store = new AppDataStore(Path.Combine(sandbox, "policy"));
        var probe = new TestVolumes { SyntheticPaths = true };
        var volumes = probe.Volumes;
        var policy = new MoverTargetPolicy(store, probe, @"C:\");
        volumes[@"C:\"] = TestVolumes.Fixed();
        Assert(await policy.SuggestTargetAsync(null) is null, "Only system volume must leave target empty");
        volumes[@"H:\"] = TestVolumes.Fixed(900, "exFAT");
        volumes[@"G:\"] = TestVolumes.Fixed(500);
        volumes[@"E:\"] = TestVolumes.Fixed(500);
        volumes[@"F:\"] = TestVolumes.Fixed(400);
        volumes[@"I:\"] = volumes[@"C:\"] with { FreeBytes = 5000 };
        Assert(await policy.SuggestTargetAsync(null) == @"E:\DiskCat_Moved", "NTFS, free space and drive-letter tie breaker");
        foreach (var partial in new[] { "C:", "\"C:\\folder\"", @"Z:\unavailable" })
        {
            Assert(await policy.SuggestTargetAsync(partial) == @"E:\DiskCat_Moved", "Unresolved source cleared a valid recommendation");
            Assert(!(await policy.CheckTargetAsync(partial, @"E:\manual")).Allowed,
                "A partial source must still be rejected before confirmation");
        }
        var rootCheck = await policy.CheckTargetAsync(null, @"E:\");
        Assert(!rootCheck.Allowed && rootCheck.Reason.Contains("盘符根目录") && rootCheck.Reason.Contains(@"E:\DiskCat_Moved"),
            "A drive root must prompt for a child directory on that drive");
        Assert(await policy.SuggestTargetAsync(@"E:\app") == @"G:\DiskCat_Moved", "Source volume not excluded");
        Assert(await policy.SuggestTargetAsync(@"G:\app") == @"E:\DiskCat_Moved", "Source change not reflected");
        Assert((await policy.CheckTargetAsync(null, @"H:\中文 目录\")).Allowed, "Manual non-NTFS local drive should be valid");
        volumes.Remove(@"F:\");
        volumes.Remove(@"G:\");
        volumes.Remove(@"E:\");
        Assert(await policy.SuggestTargetAsync(null) == @"H:\DiskCat_Moved", "Non-NTFS fallback should remain available");
        volumes.Remove(@"H:\");
        var good = TestVolumes.Fixed();
        foreach (var bad in new[]
        {
            good with { Ready = false }, good with { Type = DriveType.Network }, good with { Type = DriveType.Removable },
            good with { Bus = StorageBus.Usb }, good with { Hotplug = true }, good with { Removable = true },
            good with { Bus = StorageBus.Unknown }, good with { Id = null }, good with { Hotplug = null },
            good with { FreeBytes = null }, good with { Removable = null }
        })
        {
            volumes[@"E:\"] = bad;
            var check = await policy.CheckTargetAsync(null, @"E:\manual");
            Assert(!check.Allowed && check.Reason.Length > 0 && await policy.SuggestTargetAsync(null) is null,
                "Rejected volume accepted manually or automatically: " + bad);
        }
        Assert((await policy.CheckTargetAsync(null, @"D:\absent")).Reason.Contains("无法确认是本地固定盘"),
            "Probe failure needs a specific reason");
        foreach (var path in new[] { @"\\host\share", @"\\?\C:\data", "C:", @"C:\..\data", @"C:\*", @"C:\db_storage",
                     @"C:\Windows\System32", @"C:\.DiskCat_Quarantine", @"C:\%TEMP%", "C:\\bad\0dir", @"C:\Recovery\x" })
            Assert(!(await policy.CheckTargetAsync(null, path)).Allowed, "Rejected input allowed: " + path);
    }

    private sealed class MoverProgress(Action<MoverProgressInfo> onReport) : IProgress<MoverProgressInfo>
    {
        public void Report(MoverProgressInfo value) => onReport(value);
    }

    private static async Task TestMoverVolumeChanges(string sandbox)
    {
        string At(string sub) => Path.Combine(sandbox, "guard19", sub);
        var store = new AppDataStore(At("internal"));
        var volumes = new TestVolumes();
        var policy = volumes.ForSandbox(store);
        var mover = new JunctionMoverService(store, new QuarantineService(store), policy);
        var drive = Path.GetPathRoot(sandbox)!;
        var original = volumes.Volumes[drive];
        var src = At("source");
        var data = Sample(At(@"source\keep"), 32);
        var parent = At(@"new\parent");
        var checkedTarget = await policy.CheckTargetAsync(src, parent);
        Assert(checkedTarget.Allowed && checkedTarget.SameVolume && checkedTarget.VolumeId == original.Id &&
            checkedTarget.NormalizedPath == parent && !Directory.Exists(At("new")), "Read-only same-volume preflight");

        async Task Blocked(Func<Task> move, string message, bool preflight = true)
        {
            string? failure = null;
            try { await move(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { failure = ex.Message; }
            Assert(failure?.Contains(message, StringComparison.Ordinal) == true, $"Expected {message}, got {failure}");
            Assert(!Win32Native.IsReparsePoint(src) && File.ReadAllBytes(data).SequenceEqual(new byte[32]) &&
                !File.Exists(store.JunctionsManifestPath) && !File.Exists(store.QuarantineManifestPath) &&
                !Directory.EnumerateDirectories(At(""), "*.diskcat_moving_bak_*").Any(), "Unexpected source or manifest changes");
            if (preflight) Assert(!Directory.Exists(At("new")), "Preflight wrote target directories");
        }

        Directory.CreateDirectory(At("external"));
        Win32Native.CreateJunction(At("link"), At("external"));
        await Blocked(() => mover.MoveWithJunctionAsync("C:", parent), "源目录");
        await Blocked(() => mover.MoveWithJunctionAsync(src, At(@"link\new\child")), "联接点");
        Assert(!Directory.Exists(At(@"external\new")), "Traversed target ancestor junction");
        await Blocked(() => mover.MoveWithJunctionAsync(src, At(@"source\child")), "嵌套");
        await Blocked(() => mover.MoveWithJunctionAsync(src, At("")), "嵌套");
        await Blocked(() => mover.MoveWithJunctionAsync(src, At(@"internal\child")), "保护");
        await Blocked(() => mover.MoveWithJunctionAsync(src, At(@"source\..\new")), "完整目标目录");
        volumes.Volumes[drive] = original with { FreeBytes = null };
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent), "可用空间");
        volumes.Volumes[drive] = original with { FreeBytes = 64L * 1024 * 1024 };
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent), "空间不足");
        volumes.Volumes[drive] = original with { Bus = StorageBus.Usb };
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent), "外接");
        volumes.Volumes[drive] = original with { Ready = false };
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent, checkedTarget.VolumeId), "未就绪");
        volumes.Volumes[drive] = TestVolumes.Fixed();
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent, checkedTarget.VolumeId), "卷标识");
        volumes.Volumes[drive] = original;
        var sentinel = Path.Combine(parent, "source", "replacement");
        var swappedBeforeWrite = new MoverProgress(p =>
        {
            if (p.StepIndex != 2) return;
            volumes.Volumes[drive] = TestVolumes.Fixed();
            File.WriteAllText(sentinel, "before");
        });
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent, checkedTarget.VolumeId, swappedBeforeWrite), "已停止复制", false);
        Assert(File.ReadAllText(sentinel) == "before" && !File.Exists(Path.Combine(parent, "source", "keep")),
            "Copy proceeded after volume changed");
        volumes.Volumes[drive] = original;
        parent = At(@"next\parent");
        sentinel = Path.Combine(parent, "source", "replacement");
        var progress = new MoverProgress(p =>
        {
            if (p.StepIndex != 3) return;
            Assert(File.Exists(Path.Combine(parent, "source", "keep")), "Expected a complete copy before change");
            volumes.Volumes[drive] = TestVolumes.Fixed();
            File.WriteAllText(sentinel, "untouched");
        });
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent, checkedTarget.VolumeId, progress), "卷标识", false);
        Assert(File.ReadAllText(sentinel) == "untouched", "Cleanup touched replacement volume");
        volumes.Volumes[drive] = original;
        parent = At("same-volume");
        sentinel = Path.Combine(parent, "source", "replacement");
        var replacedFolder = new MoverProgress(p =>
        {
            if (p.StepIndex != 3) return;
            Directory.Move(Path.Combine(parent, "source"), At("previous-copy"));
            Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);
            File.WriteAllText(sentinel, "replacement folder");
        });
        await Blocked(() => mover.MoveWithJunctionAsync(src, parent, replacedFolder), "目标目录已变化", false);
        Assert(File.ReadAllText(sentinel) == "replacement folder", "Cleanup touched a same-volume replacement");

        var moved = await mover.MoveWithJunctionAsync(src, At("legacy-target"));
        volumes.Volumes[drive] = original with { Bus = StorageBus.Usb, Hotplug = true };
        Assert(!(await policy.CheckTargetAsync(null, moved.TargetPath)).Allowed && await policy.SuggestTargetAsync(null) is null,
            "USB simulation should make the previously managed target ineligible");
        var restored = await mover.MoveBackAsync(moved.Id);
        Assert(restored.BackupArchived && !Win32Native.IsReparsePoint(src) && File.ReadAllBytes(data).SequenceEqual(new byte[32])
            && !Directory.Exists(moved.TargetPath) && store.LoadMovedJunctions().Count == 0,
            "Restoring a legacy USB target must remain possible even though new moves are blocked");
    }
}
