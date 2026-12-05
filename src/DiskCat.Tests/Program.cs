using System.Text;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using DiskCat.Core.Services;
using DiskCat.Core.Storage;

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
            var mover = new JunctionMoverService(store, quarantine);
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
}
