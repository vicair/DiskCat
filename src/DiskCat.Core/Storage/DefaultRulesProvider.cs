using DiskCat.Core.Models;

namespace DiskCat.Core.Storage;

public static class DefaultRulesProvider
{
    public static List<CleanupRule> CreateDefaultRules() =>
    [
        // === 1. 系统临时与缓存 ===
        new CleanupRule
        {
            Id = "win-user-temp",
            Name = "用户临时文件 (%TEMP%)",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "各类软件安装与运行时产生的临时文件，可安全清理（占用中的文件会自动跳过）。",
            PathPatterns = [@"%TEMP%"],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "win-sys-temp",
            Name = "Windows 系统临时目录",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "C:\\Windows\\Temp 下的系统级临时文件与日志。",
            PathPatterns = [@"%WINDIR%\Temp"],
            CleanContentsOnly = true,
            RequiresAdmin = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "win-dx-shader",
            Name = "DirectX & 显卡着色器缓存",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "DirectX、NVIDIA、AMD 着色器编译缓存，清理后游戏/应用会按需自动重建。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\D3DSCache",
                @"%LOCALAPPDATA%\NVIDIA\DXCache",
                @"%LOCALAPPDATA%\NVIDIA\GLCache",
                @"%LOCALAPPDATA%\AMD\DxCache",
                @"%LOCALAPPDATA%\AMD\GLCache"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "win-crash-dumps",
            Name = "程序崩溃转储 (CrashDumps / Minidump)",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "应用或系统崩溃时遗留的大型 .dmp 调试文件，经常占用数 GB。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\CrashDumps",
                @"%WINDIR%\Minidump"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "win-update-cache",
            Name = "Windows 更新下载缓存",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "Windows Update 已下载的安装包残留（部分需管理员权限）。",
            PathPatterns = [@"%WINDIR%\SoftwareDistribution\Download"],
            CleanContentsOnly = true,
            RequiresAdmin = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "win-thumb-cache",
            Name = "缩略图与图标缓存",
            Group = "系统垃圾",
            Category = RuleCategory.SystemJunk,
            Risk = RiskLevel.Safe,
            Description = "资源管理器预览缩略图缓存（thumbcache_*.db），删除后自动重建。",
            PathPatterns = [@"%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db"],
            CleanContentsOnly = false,
            DefaultSelected = true
        },

        // === 2. 浏览器缓存 ===
        new CleanupRule
        {
            Id = "browser-chrome",
            Name = "Google Chrome 网页与代码缓存",
            Group = "浏览器缓存",
            Category = RuleCategory.BrowserCache,
            Risk = RiskLevel.Safe,
            Description = "仅清理 Chrome 缓存目录，保留书签、密码、Cookie 与扩展。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\GPUCache"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "browser-edge",
            Name = "Microsoft Edge 网页与代码缓存",
            Group = "浏览器缓存",
            Category = RuleCategory.BrowserCache,
            Risk = RiskLevel.Safe,
            Description = "仅清理 Edge 缓存目录，不影响登录状态、收藏夹与历史记录。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\GPUCache"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "browser-firefox",
            Name = "Firefox / Brave 浏览器缓存",
            Group = "浏览器缓存",
            Category = RuleCategory.BrowserCache,
            Risk = RiskLevel.Safe,
            Description = "清理 Firefox 与 Brave 的网页缓存文件。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Code Cache"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },

        // === 3. 聊天与办公软件缓存（严格避开聊天数据库）===
        new CleanupRule
        {
            Id = "chat-wechat-cache",
            Name = "微信（WeChat）临时图片/视频缓存",
            Group = "聊天与办公缓存",
            Category = RuleCategory.ChatAppCache,
            Risk = RiskLevel.Moderate,
            Description = "仅扫描微信的缓存、缩略图与临时目录，严格保护 Msg 聊天记录数据库本体。",
            PathPatterns =
            [
                @"%USERPROFILE%\Documents\WeChat Files\*\FileStorage\Cache",
                @"%USERPROFILE%\Documents\WeChat Files\*\FileStorage\Temp",
                @"%USERPROFILE%\Documents\WeChat Files\*\FileStorage\General\Data",
                @"%APPDATA%\Tencent\WeChat\All Users\CefResources",
                @"%APPDATA%\Tencent\xwechat\radium\web\Cache"
            ],
            ExcludeSubstrings = ["\\Msg\\", ".db"],
            CleanContentsOnly = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "chat-qq-cache",
            Name = "QQ / TIM 临时缓存与日志",
            Group = "聊天与办公缓存",
            Category = RuleCategory.ChatAppCache,
            Risk = RiskLevel.Moderate,
            Description = "清理 QQ / NTQQ 缓存与日志，不触碰核心聊天数据库。",
            PathPatterns =
            [
                @"%USERPROFILE%\Documents\Tencent Files\*\Image\C2C",
                @"%USERPROFILE%\Documents\Tencent Files\*\Image\Group2",
                @"%USERPROFILE%\Documents\Tencent Files\*\nt_qq\nt_data\Pic",
                @"%APPDATA%\Tencent\QQ\Temp",
                @"%APPDATA%\Tencent\Logs"
            ],
            ExcludeSubstrings = ["nt_db", "Msg2.0.db", "Msg3.0.db"],
            CleanContentsOnly = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "chat-lark-dingtalk",
            Name = "飞书 / 钉钉 界面与媒体缓存",
            Group = "聊天与办公缓存",
            Category = RuleCategory.ChatAppCache,
            Risk = RiskLevel.Moderate,
            Description = "清理飞书（Lark/Feishu）与钉钉的 WebView 缓存及日志文件。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\LarkShell\sdk_storage\*\log",
                @"%APPDATA%\LarkShell\Cache",
                @"%APPDATA%\Feishu\Cache",
                @"%APPDATA%\DingTalk\Cache",
                @"%APPDATA%\DingTalk\log"
            ],
            CleanContentsOnly = true,
            DefaultSelected = false
        },

        // === 4. 开发工具与包管理器缓存 ===
        new CleanupRule
        {
            Id = "dev-pip-uv",
            Name = "Python (pip / uv) 下载缓存",
            Group = "包管理器缓存",
            Category = RuleCategory.DevPackages,
            Risk = RiskLevel.Safe,
            Description = "pip 与 uv 缓存的 wheel/tar 包，清理不影响已安装的虚拟环境。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\pip\cache",
                @"%LOCALAPPDATA%\uv\cache"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "dev-conda-pkgs",
            Name = "Conda / Miniconda 包缓存 (pkgs)",
            Group = "包管理器缓存",
            Category = RuleCategory.DevPackages,
            Risk = RiskLevel.Moderate,
            Description = "Conda 下载解压后的归档包（.conda/.tar.bz2），清理可释放数 GB 空间。",
            PathPatterns =
            [
                @"%USERPROFILE%\miniconda3\pkgs\*.tar.bz2",
                @"%USERPROFILE%\miniconda3\pkgs\*.conda",
                @"%USERPROFILE%\anaconda3\pkgs\*.tar.bz2",
                @"%USERPROFILE%\anaconda3\pkgs\*.conda",
                @"%USERPROFILE%\.conda\pkgs\*.tar.bz2",
                @"%USERPROFILE%\.conda\pkgs\*.conda"
            ],
            CleanContentsOnly = false,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "dev-node-pkg",
            Name = "Node.js (npm / pnpm / yarn) 缓存",
            Group = "包管理器缓存",
            Category = RuleCategory.DevPackages,
            Risk = RiskLevel.Safe,
            Description = "npm-cache、pnpm store 缓存与 Yarn 缓存，下次安装按需重新拉取。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\npm-cache",
                @"%APPDATA%\npm-cache",
                @"%LOCALAPPDATA%\Yarn\Cache",
                @"%LOCALAPPDATA%\pnpm\store"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "dev-dotnet-nuget",
            Name = ".NET / NuGet 全局包缓存",
            Group = "包管理器缓存",
            Category = RuleCategory.DevPackages,
            Risk = RiskLevel.Moderate,
            Description = "NuGet HTTP 缓存与本地插件缓存（保留已恢复项目代码，重新 build 会自动恢复）。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\NuGet\v3-cache",
                @"%LOCALAPPDATA%\NuGet\plugins-cache",
                @"%USERPROFILE%\.nuget\packages"
            ],
            CleanContentsOnly = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "dev-rust-java",
            Name = "Rust (Cargo) & Java (Gradle / Maven) 缓存",
            Group = "包管理器缓存",
            Category = RuleCategory.DevPackages,
            Risk = RiskLevel.Moderate,
            Description = "Cargo registry 源码包、Gradle 缓存与 Maven 本地仓库。",
            PathPatterns =
            [
                @"%USERPROFILE%\.cargo\registry\cache",
                @"%USERPROFILE%\.cargo\registry\src",
                @"%USERPROFILE%\.gradle\caches",
                @"%USERPROFILE%\.m2\repository"
            ],
            CleanContentsOnly = true,
            DefaultSelected = false
        },

        // === 5. AI 模型与现代 IDE 缓存 ===
        new CleanupRule
        {
            Id = "ai-hf-torch",
            Name = "AI 模型缓存 (HuggingFace / PyTorch / Whisper)",
            Group = "AI 模型与权重",
            Category = RuleCategory.AiAndIde,
            Risk = RiskLevel.Caution,
            Description = "HuggingFace、PyTorch、Whisper 等本地大模型权重缓存（通常数十 GB，重下耗时，建议移入隔离区确认）。",
            PathPatterns =
            [
                @"%USERPROFILE%\.cache\huggingface\hub",
                @"%USERPROFILE%\.cache\torch\hub",
                @"%USERPROFILE%\.cache\whisper",
                @"%USERPROFILE%\.cache\modelscope\hub"
            ],
            CleanContentsOnly = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "ai-ollama-models",
            Name = "Ollama 本地模型目录",
            Group = "AI 模型与权重",
            Category = RuleCategory.AiAndIde,
            Risk = RiskLevel.Caution,
            Description = "Ollama 本地拉取的大模型 blobs（建议先确认是否还要用，或直接用“无损搬家”迁至大盘）。",
            PathPatterns = [@"%USERPROFILE%\.ollama\models\blobs"],
            CleanContentsOnly = true,
            DefaultSelected = false
        },
        new CleanupRule
        {
            Id = "ide-vscode-cursor",
            Name = "VS Code / Cursor / Windsurf 缓存与日志",
            Group = "AI IDE 与编辑器",
            Category = RuleCategory.AiAndIde,
            Risk = RiskLevel.Safe,
            Description = "清理编辑器 Cache、CachedData、GPUCache 与旧日志，不影响插件、配置与登录态。",
            PathPatterns =
            [
                @"%APPDATA%\Code\Cache",
                @"%APPDATA%\Code\CachedData",
                @"%APPDATA%\Code\CachedExtensionVSIXs",
                @"%APPDATA%\Code\logs",
                @"%APPDATA%\Cursor\Cache",
                @"%APPDATA%\Cursor\CachedData",
                @"%APPDATA%\Cursor\logs",
                @"%APPDATA%\Windsurf\Cache",
                @"%APPDATA%\Windsurf\CachedData",
                @"%APPDATA%\Windsurf\logs"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        },
        new CleanupRule
        {
            Id = "ide-jetbrains",
            Name = "JetBrains 系列 IDE 索引缓存与日志",
            Group = "AI IDE 与编辑器",
            Category = RuleCategory.AiAndIde,
            Risk = RiskLevel.Safe,
            Description = "清理 IntelliJ / PyCharm / Rider / WebStorm 的缓存与旧日志（下次打开项目会自动重建索引）。",
            PathPatterns =
            [
                @"%LOCALAPPDATA%\JetBrains\*\caches",
                @"%LOCALAPPDATA%\JetBrains\*\log"
            ],
            CleanContentsOnly = true,
            DefaultSelected = true
        }
    ];
}
