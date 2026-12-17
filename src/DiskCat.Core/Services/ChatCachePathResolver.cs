using System.Text;
using DiskCat.Core.Models;
using DiskCat.Core.Security;
using Microsoft.Win32;

namespace DiskCat.Core.Services;

internal sealed record ChatConfigSources(string Profile, string Documents, string PublicDocuments,
    string Roaming, Func<string?> ReadWeChatPath)
{
    internal static ChatConfigSources Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        () =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Tencent\WeChat");
            return key?.GetValue("FileSavePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        });
}

internal enum ChatCacheKind { Regular, WeChat4Temp }
internal readonly record struct ChatCachePath(string Path, ChatCacheKind Kind);

// One resolver per scan. Read only the configuration for a surviving, unique account template.
internal sealed class ChatCachePathResolver(ChatConfigSources sources, string appDataDir)
{
    private const int MaxConfigBytes = 16 * 1024;
    private const int MaxAccounts = 512;
    private const int MaxConfigs = 32;
    private const string Qq = "chat-qq-cache";
    private const string WeChat = "chat-wechat-cache";
    private const string QqRoot = "Tencent Files";
    private const string LegacyRoot = "WeChat Files";
    private const string ModernRoot = "xwechat_files";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] QqSuffixes = [@"Image\C2C", @"Image\Group2", @"nt_qq\nt_data\Pic"];
    private static readonly string[] LegacySuffixes = [@"FileStorage\Cache", @"FileStorage\Temp", @"FileStorage\General\Data"];
    private static readonly HashSet<string> Reserved = new(IgnoreCase)
    {
        "All Users", "AllUsers", "all_users", "shared", "backup", "backups", "backupfiles",
        "attachment", "attachments", "attach", "msg", "message", "messages", "config", "login",
        "applet", "common", "public", "cache", "temp", "db_storage", "wxwork"
    };

    private List<string>? _qqRoots;
    private List<string>? _legacyRoots;
    private List<string>? _modernRoots;

    internal static bool CanResolve(CleanupRule rule, List<CleanupRule> allRules) =>
        rule.Category == RuleCategory.ChatAppCache && rule.CleanContentsOnly && rule.Enabled &&
        (IgnoreCase.Equals(rule.Id, Qq) || IgnoreCase.Equals(rule.Id, WeChat)) &&
        allRules.Count(r => IgnoreCase.Equals(r.Id, rule.Id)) == 1;

    internal static bool IsAccountTemplate(string pattern, string id)
    {
        var qq = IgnoreCase.Equals(id, Qq);
        return (qq ? QqSuffixes : LegacySuffixes).Any(s =>
            IgnoreCase.Equals(pattern, Template(qq ? QqRoot : LegacyRoot, s)));
    }

    private static string Template(string root, string suffix) => $@"%USERPROFILE%\Documents\{root}\*\{suffix}";

    internal IEnumerable<ChatCachePath> Resolve(CleanupRule rule, CancellationToken ct)
    {
        bool qq = IgnoreCase.Equals(rule.Id, Qq);
        string folder = qq ? QqRoot : LegacyRoot;
        var suffixes = (qq ? QqSuffixes : LegacySuffixes)
            .Where(s => rule.PathPatterns.Contains(Template(folder, s), IgnoreCase)).ToArray();
        if (suffixes.Length == 0) yield break;

        var roots = qq ? _qqRoots ??= ReadRoots(QqRoot, ct) : _legacyRoots ??= ReadRoots(LegacyRoot, ct);
        foreach (var root in roots)
        {
            foreach (var account in Accounts(root, qq, ct))
            {
                foreach (var suffix in suffixes)
                {
                    var path = Path.Combine(account, suffix);
                    if (Accessible(path)) yield return new(path, ChatCacheKind.Regular);
                }
            }
        }

        if (qq || !suffixes.Any(s => s == LegacySuffixes[0] || s == LegacySuffixes[1])) yield break;
        foreach (var root in _modernRoots ??= ReadRoots(ModernRoot, ct))
        {
            foreach (var account in Accounts(root, false, ct))
            {
                if (!PathGuard.HasSafeChain(Path.Combine(account, "db_storage"))) continue;
                if (suffixes.Contains(LegacySuffixes[0]) && Accessible(Path.Combine(account, "cache")))
                    yield return new(Path.Combine(account, "cache"), ChatCacheKind.Regular);
                if (suffixes.Contains(LegacySuffixes[1]) && Accessible(Path.Combine(account, "temp"), allowTemp: true))
                    yield return new(Path.Combine(account, "temp"), ChatCacheKind.WeChat4Temp);
            }
        }
    }

    private List<string> ReadRoots(string folder, CancellationToken ct)
    {
        var roots = new HashSet<string>(IgnoreCase);
        void Standard(string parent, string child)
        {
            if (PathGuard.TryLocalPath(parent, out var p)) roots.Add(Path.Combine(p, child));
        }

        Standard(sources.Documents, folder);
        Standard(sources.Profile, folder == ModernRoot ? folder : Path.Combine("Documents", folder));

        string? KnownRoot(string? value)
        {
            if (!PathGuard.TryLocalPath(value, out var path)) return null;
            var root = IgnoreCase.Equals(Path.GetFileName(path), folder) ? path : Path.Combine(path, folder);
            return Accessible(root) ? root : null;
        }

        if (folder == QqRoot)
        {
            var text = ReadConfig(Path.Combine(sources.PublicDocuments, @"Tencent\QQ\UserDataInfo.ini"));
            if (PathGuard.TryLocalPath(ParseQq(text), out var path))
            {
                var named = KnownRoot(path);
                // Never enumerate a volume root. Reject a location with two possible account layouts.
                bool direct = !PathGuard.IsDriveRoot(path) && !IgnoreCase.Equals(Path.GetFileName(path), folder)
                    && Accessible(path) && Accounts(path, true, ct).Any(account =>
                        Accessible(Path.Combine(account, "Image")) || Accessible(Path.Combine(account, "nt_qq")));
                if (direct && named is null) roots.Add(path);
                if (!direct && named is not null) roots.Add(named);
            }
        }
        else if (folder == LegacyRoot)
        {
            var configured = ReadConfig(Path.Combine(sources.Roaming, @"Tencent\WeChat\All Users\config\3ebffe94.ini"));
            var root = KnownRoot(configured);
            if (root is null && !IgnoreCase.Equals(configured, "MyDocument:"))
            {
                try { root = KnownRoot(sources.ReadWeChatPath()); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            if (root is not null) roots.Add(root);
        }
        else
        {
            var config = Path.Combine(sources.Roaming, @"Tencent\xwechat\config");
            if (Accessible(config))
            {
                var found = new HashSet<string>(IgnoreCase);
                foreach (var ini in Enumerate(config, "*.ini", MaxConfigs))
                {
                    ct.ThrowIfCancellationRequested();
                    if (KnownRoot(ReadConfig(ini)) is { } root) found.Add(root);
                }
                if (found.Count == 1) roots.Add(found.Single());
            }
        }
        return roots.Where(r => Accessible(r)).ToList();
    }

    private IEnumerable<string> Accounts(string root, bool qq, CancellationToken ct)
    {
        foreach (var dir in Enumerate(root, null, MaxAccounts))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if (Reserved.Contains(name) || (qq && !name.All(char.IsAsciiDigit)) || !Accessible(dir)) continue;
            yield return dir;
        }
    }

    private static string[] Enumerate(string root, string? pattern, int limit)
    {
        try
        {
            var items = pattern is null ? Directory.EnumerateDirectories(root) : Directory.EnumerateFiles(root, pattern);
            return items.Take(limit).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private bool Accessible(string path, bool file = false, bool allowTemp = false)
    {
        return IsAccessiblePath(path, appDataDir, file, allowTemp);
    }

    internal static bool CanClean(string path, string appDataDir)
    {
        var temp = PathGuard.IsWeChatTemp(path);
        if (!IsAccessiblePath(path, appDataDir, false, temp)) return false;
        var account = Path.GetDirectoryName(path);
        return account is not null &&
            (!IgnoreCase.Equals(Path.GetFileName(Path.GetDirectoryName(account)), ModernRoot) ||
                PathGuard.HasSafeChain(Path.Combine(account, "db_storage")));
    }

    private static bool IsAccessiblePath(string path, string appDataDir, bool file, bool allowTemp)
    {
        try
        {
            return PathGuard.TryLocalPath(path, out var local) &&
                new DriveInfo(local[..3]).DriveType is DriveType.Fixed or DriveType.Removable &&
                (allowTemp ? !PathGuard.IsHardProtected(local, out _) && !PathGuard.IsPrivatePath(local, appDataDir)
                              && !PathGuard.IsProtectedChatData(local)
                           : !PathGuard.IsForbiddenDestination(local, appDataDir)) &&
                PathGuard.HasSafeChain(local, directory: !file);
        }
        catch { return false; }
    }

    private string? ReadConfig(string path)
    {
        if (!Accessible(path, file: true)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > MaxConfigBytes) return null;
            byte[] data = new byte[stream.Length];
            stream.ReadExactly(data);
            var span = data.AsSpan();
            if (span.StartsWith(Encoding.Unicode.Preamble))
                return new UnicodeEncoding(false, true, true).GetString(span[2..]).Trim();
            if (span.StartsWith(Encoding.BigEndianUnicode.Preamble))
                return new UnicodeEncoding(true, true, true).GetString(span[2..]).Trim();
            var utf8 = new UTF8Encoding(false, true);
            if (span.StartsWith(Encoding.UTF8.Preamble)) return utf8.GetString(span[3..]).Trim();
            try { return utf8.GetString(data).Trim(); }
            catch (DecoderFallbackException)
            {
                return CodePagesEncodingProvider.Instance.GetEncoding(936,
                    EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)?.GetString(data).Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? ParseQq(string? text)
    {
        if (text is null || text.Contains('\0')) return null;
        bool active = false, seen = false;
        string? type = null, path = null;
        foreach (var line in text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith('['))
            {
                active = IgnoreCase.Equals(line, "[UserDataSet]");
                if (active && seen) return null;
                seen |= active;
                continue;
            }
            if (!active || line.StartsWith(';') || line.StartsWith('#')) continue;
            int split = line.IndexOf('=');
            if (split < 1) return null;
            var key = line[..split].Trim();
            var value = line[(split + 1)..].Trim();
            if (IgnoreCase.Equals(key, "UserDataSavePathType"))
            {
                if (type is not null) return null;
                type = value;
            }
            if (IgnoreCase.Equals(key, "UserDataSavePath"))
            {
                if (path is not null) return null;
                path = value;
            }
        }
        return type == "2" ? path : null;
    }
}
