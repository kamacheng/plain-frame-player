using System.Globalization;

namespace PlainFrame.Localization;

public static class I18n
{
    private static readonly Dictionary<string, string> ZhCn = new(StringComparer.Ordinal)
    {
        ["app.name"] = "Plain Frame",
        ["win.minimize"] = "最小化",
        ["win.maximize"] = "最大化",
        ["win.restore"] = "还原",
        ["win.exitFullscreen"] = "退出全屏",
        ["win.close"] = "关闭",

        ["empty.openFile"] = "打开文件",
        ["empty.hint"] = "拖放本地视频至此，或按 Ctrl+O 打开",

        ["osc.play"] = "播放",
        ["osc.pause"] = "暂停",
        ["osc.prev"] = "上一集",
        ["osc.next"] = "下一集",
        ["osc.mute"] = "静音",
        ["osc.unmute"] = "取消静音",
        ["osc.settings"] = "设置",
        ["osc.panel"] = "音轨字幕与列表",
        ["osc.timeFormat"] = "点击切换时间 / 时间码 / 帧号",

        ["panel.tracks"] = "音轨与字幕",
        ["panel.playlist"] = "播放列表",
        ["panel.collapse"] = "收起面板",
        ["panel.audio"] = "音轨",
        ["panel.subtitles"] = "字幕",
        ["panel.none"] = "关闭",
        ["panel.noAudio"] = "无可用音轨",
        ["panel.noSub"] = "无内置字幕",
        ["panel.loadSub"] = "加载外挂字幕…",
        ["panel.adjust"] = "微调",
        ["panel.delay"] = "延迟",
        ["panel.position"] = "位置",
        ["panel.size"] = "大小",
        ["panel.brightness"] = "亮度",
        ["panel.reset"] = "重置",

        ["pl.empty"] = "播放列表为空",
        ["pl.addTooltip"] = "添加视频",
        ["pl.clearTooltip"] = "清空列表",
        ["pl.showDur"] = "显隐视频时长 (F4)",
        ["pl.removeFromList"] = "从列表移除",
        ["pl.repeatOff"] = "顺序",
        ["pl.repeatAll"] = "列表循环",
        ["pl.repeatOne"] = "单曲循环",
        ["pl.shuffle"] = "随机播放",
        ["pl.dropHint"] = "松开以追加到播放列表",

        ["set.title"] = "设置",
        ["set.shortcuts"] = "快捷键",
        ["set.about"] = "关于",
        ["set.secGeneral"] = "通用",
        ["set.secPlayDecode"] = "播放与解码",
        ["set.frost"] = "毛玻璃通透度",
        ["set.longPressSpeed"] = "长按方向键倍速",
        ["set.screenshotDir"] = "截图保存位置",
        ["set.changeDir"] = "更改",
        ["set.openDir"] = "打开目录",
        ["set.hwdec"] = "硬件解码",
        ["set.hwdecAuto"] = "自动",
        ["set.hwdecCopy"] = "安全",
        ["set.hwdecNo"] = "软解",
        ["set.uiLang"] = "界面语言",
        ["set.langSystem"] = "系统",
        ["set.langZh"] = "中文",

        ["about.checkUpdate"] = "检查更新",
        ["about.checking"] = "检查中…",
        ["about.upToDate"] = "已是最新",
        ["about.newVersion"] = "下载 v{v} ↗",
        ["about.checkFailed"] = "检查失败，重试",

        ["sc.secPlay"] = "播放与进度",
        ["sc.playPause"] = "播放 / 暂停",
        ["sc.seekShort"] = "快退 / 快进 5s",
        ["sc.seekHold"] = "长按临时倍速",
        ["sc.holdPrefix"] = "长按",
        ["sc.frameAny"] = "单帧后退 / 前进",
        ["sc.prevNext"] = "上一集 / 下一集",

        ["sc.secAudio"] = "音量与画面",
        ["sc.volume"] = "音量 ±5%",
        ["sc.mute"] = "静音切换",
        ["sc.fullscreen"] = "全屏 / 退出",
        ["sc.screenshot"] = "保存截图",
        ["sc.ontop"] = "窗口置顶",

        ["sc.secFileWin"] = "文件与窗口",
        ["sc.openFile"] = "打开文件",
        ["sc.openSettings"] = "打开设置",
        ["sc.esc"] = "收起 / 退全屏",

        ["sc.secList"] = "播放列表",
        ["sc.toggleDur"] = "显隐列表时长",
        ["sc.delList"] = "从列表移除",
        ["sc.trashFile"] = "移入回收站",

        ["menu.openFile"] = "打开文件…",
        ["menu.speed"] = "倍速",
        ["menu.aspect"] = "画面比例",
        ["menu.aspectDefault"] = "原始",
        ["menu.fullscreen"] = "全屏",
        ["menu.alwaysOnTop"] = "窗口置顶",
        ["menu.screenshot"] = "截图",
        ["menu.settings"] = "设置…",
        ["menu.about"] = "关于",

        ["toast.paused"] = "暂停",
        ["toast.playing"] = "播放",
        ["toast.volume"] = "音量 {v}%",
        ["toast.muted"] = "静音",
        ["toast.screenshotSaved"] = "已保存截图并复制",
        ["toast.screenshotFailed"] = "截图失败",
        ["toast.trashed"] = "已移入回收站：{name}",
        ["toast.trashFailed"] = "无法移入回收站：{name}",
        ["toast.subLoaded"] = "已加载外挂字幕",
        ["toast.seekFwd"] = "+{n}s",
        ["toast.seekBack"] = "-{n}s",
        ["toast.speed"] = "倍速 {v}×",
        ["toast.alwaysOnTopOn"] = "窗口置顶：开",
        ["toast.alwaysOnTopOff"] = "窗口置顶：关",
        ["toast.durOn"] = "已显示列表时长",
        ["toast.durOff"] = "已隐藏列表时长",
        ["toast.mpvMissing"] = "未找到 libmpv-2.dll"
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        ["app.name"] = "Plain Frame",
        ["win.minimize"] = "Minimize",
        ["win.maximize"] = "Maximize",
        ["win.restore"] = "Restore",
        ["win.exitFullscreen"] = "Exit Fullscreen",
        ["win.close"] = "Close",

        ["empty.openFile"] = "Open File",
        ["empty.hint"] = "Drop media here or press Ctrl+O",

        ["osc.play"] = "Play",
        ["osc.pause"] = "Pause",
        ["osc.prev"] = "Previous",
        ["osc.next"] = "Next",
        ["osc.mute"] = "Mute",
        ["osc.unmute"] = "Unmute",
        ["osc.settings"] = "Settings",
        ["osc.panel"] = "Tracks & Playlist",
        ["osc.timeFormat"] = "Click to cycle Time / Timecode / Frame",

        ["panel.tracks"] = "Audio & Sub",
        ["panel.playlist"] = "Playlist",
        ["panel.collapse"] = "Collapse panel",
        ["panel.audio"] = "Audio",
        ["panel.subtitles"] = "Subtitles",
        ["panel.none"] = "Off",
        ["panel.noAudio"] = "No audio tracks",
        ["panel.noSub"] = "No embedded subtitles",
        ["panel.loadSub"] = "Load External Subtitle…",
        ["panel.adjust"] = "Adjust",
        ["panel.delay"] = "Delay",
        ["panel.position"] = "Position",
        ["panel.size"] = "Size",
        ["panel.brightness"] = "Brightness",
        ["panel.reset"] = "Reset",

        ["pl.empty"] = "Playlist is empty",
        ["pl.addTooltip"] = "Add videos",
        ["pl.clearTooltip"] = "Clear playlist",
        ["pl.showDur"] = "Toggle durations (F4)",
        ["pl.removeFromList"] = "Remove from list",
        ["pl.repeatOff"] = "Order",
        ["pl.repeatAll"] = "Loop All",
        ["pl.repeatOne"] = "Loop One",
        ["pl.shuffle"] = "Shuffle",
        ["pl.dropHint"] = "Drop to append to playlist",

        ["set.title"] = "Settings",
        ["set.shortcuts"] = "Shortcuts",
        ["set.about"] = "About",
        ["set.secGeneral"] = "General",
        ["set.secPlayDecode"] = "Playback & Decoding",
        ["set.frost"] = "Glass Transparency",
        ["set.longPressSpeed"] = "Hold Arrow Speed",
        ["set.screenshotDir"] = "Screenshot Folder",
        ["set.changeDir"] = "Change",
        ["set.openDir"] = "Open Folder",
        ["set.hwdec"] = "Hardware Decoding",
        ["set.hwdecAuto"] = "Auto",
        ["set.hwdecCopy"] = "Safe",
        ["set.hwdecNo"] = "Off",
        ["set.uiLang"] = "Language",
        ["set.langSystem"] = "System",
        ["set.langZh"] = "中文",

        ["about.checkUpdate"] = "Check for Updates",
        ["about.checking"] = "Checking…",
        ["about.upToDate"] = "Up to Date",
        ["about.newVersion"] = "Download v{v} ↗",
        ["about.checkFailed"] = "Check Failed, Retry",

        ["sc.secPlay"] = "Playback & Seeking",
        ["sc.playPause"] = "Play / Pause",
        ["sc.seekShort"] = "Seek −5s / +5s",
        ["sc.seekHold"] = "Hold Speed Scrub",
        ["sc.holdPrefix"] = "Hold",
        ["sc.frameAny"] = "Frame Back / Fwd",
        ["sc.prevNext"] = "Prev / Next Item",

        ["sc.secAudio"] = "Audio & Display",
        ["sc.volume"] = "Volume ±5%",
        ["sc.mute"] = "Mute Toggle",
        ["sc.fullscreen"] = "Fullscreen",
        ["sc.screenshot"] = "Screenshot",
        ["sc.ontop"] = "Always on Top",

        ["sc.secFileWin"] = "File & Window",
        ["sc.openFile"] = "Open File",
        ["sc.openSettings"] = "Settings",
        ["sc.esc"] = "Close / Exit FS",

        ["sc.secList"] = "Playlist",
        ["sc.toggleDur"] = "Toggle Durations",
        ["sc.delList"] = "Remove Item",
        ["sc.trashFile"] = "Move to Trash",

        ["menu.openFile"] = "Open File…",
        ["menu.speed"] = "Speed",
        ["menu.aspect"] = "Aspect Ratio",
        ["menu.aspectDefault"] = "Auto",
        ["menu.fullscreen"] = "Fullscreen",
        ["menu.alwaysOnTop"] = "Always on Top",
        ["menu.screenshot"] = "Screenshot",
        ["menu.settings"] = "Settings…",
        ["menu.about"] = "About",

        ["toast.paused"] = "Paused",
        ["toast.playing"] = "Playing",
        ["toast.volume"] = "Volume {v}%",
        ["toast.muted"] = "Muted",
        ["toast.screenshotSaved"] = "Screenshot saved & copied",
        ["toast.screenshotFailed"] = "Screenshot failed",
        ["toast.trashed"] = "Moved to Recycle Bin: {name}",
        ["toast.trashFailed"] = "Could not move to Recycle Bin: {name}",
        ["toast.subLoaded"] = "Subtitle loaded",
        ["toast.seekFwd"] = "+{n}s",
        ["toast.seekBack"] = "-{n}s",
        ["toast.speed"] = "Speed {v}×",
        ["toast.alwaysOnTopOn"] = "Always on Top: On",
        ["toast.alwaysOnTopOff"] = "Always on Top: Off",
        ["toast.durOn"] = "Playlist durations shown",
        ["toast.durOff"] = "Playlist durations hidden",
        ["toast.mpvMissing"] = "libmpv-2.dll not found"
    };

    public static bool IsChinese(string uiLanguage)
    {
        if (uiLanguage == "zh-CN") return true;
        if (uiLanguage == "en") return false;
        return CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    public static string T(string uiLanguage, string key, params (string k, object v)[] vars)
    {
        var dict = IsChinese(uiLanguage) ? ZhCn : En;
        if (!dict.TryGetValue(key, out string? s) && !En.TryGetValue(key, out s)) s = key;
        foreach (var (k, v) in vars)
        {
            s = s.Replace("{" + k + "}", Convert.ToString(v, CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal);
        }
        return s;
    }
}
