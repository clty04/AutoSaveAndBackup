// =====================================================================================
// AutoSaveAndBackup.cs —— Unity 编辑器场景自动保存与定时备份工具 v2.9
// -------------------------------------------------------------------------------------
// 功能：
//   · 按设定间隔自动保存当前场景，并复制到 Assets/_Temp/ 生成带时间戳的备份；
//   · 支持备份上限（20 / 30 / 40 个或无限）与超限自动清理；
//   · 提供「识别并清理」与「诊断信息」菜单入口。
// 兼容性：Built-in（BRP）/ URP / HDRP 通用，仅依赖 Unity 内置编辑器 API 与 .NET 基础类库。
// 菜单位置：Tools > 自动备份工具。
// 安装位置：直接放在工程 Assets 目录下即可（整份脚本以 #if UNITY_EDITOR 包裹，不进入 Player 构建）。
// 许可证：MIT（详见仓库根目录 LICENSE）。
// =====================================================================================

#if UNITY_EDITOR

using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using System.IO;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

[InitializeOnLoad]
public class AutoSaveAndBackup
{
    // ------------------------------------------------------------------ 固定配置
    private static string backupPath = "Assets/_Temp/";              // 备份路径
    private const int postPlayModeDelaySeconds = 300;                // 播放结束后延迟 5 分钟再恢复计时

    // ------------------------------------------------------------------ EditorPrefs 键（v2.7 统一前缀）
    // 所有键统一以工具名 "AutoSaveAndBackup." 开头，便于在注册表（Windows）或 plist（macOS）
    // 里一眼认出哪些配置属于本工具，也避免与工程内其他编辑器工具撞键。
    private const string PrefPrefix = "AutoSaveAndBackup.";
    private const string EnableAutoBackupKey = PrefPrefix + "Enable";                    // 总开关
    private const string LastBackupTimeKey = PrefPrefix + "LastBackupTime";              // 上次备份时间
    private const string EditorStartTimeKey = PrefPrefix + "EditorStartTime";            // 编辑器启动时间
    private const string SaveIntervalMinutesKey = PrefPrefix + "IntervalMinutes";        // 保存间隔档位（分钟）
    private const string MaxBackupCountKey = PrefPrefix + "MaxCount";                    // 备份数量上限

    // ------------------------------------------------------------------ 旧键名（仅用于一次性迁移）
    // v2.6 及以前使用的不带前缀的键名。这些字面量只被 MigrateLegacyPrefs 读取，
    // 代码里不会再往旧键写入；旧键本身也保留不删，方便你随时回滚到 v2.6 而配置不丢。
    private const string LegacyEnableAutoBackupKey = "EnableAutoBackup";
    private const string LegacyLastBackupTimeKey = "LastBackupTime";
    private const string LegacyEditorStartTimeKey = "EditorStartTime";
    private const string LegacySaveIntervalMinutesKey = "AutoBackupIntervalMinutes";
    private const string LegacyMaxBackupCountKey = "AutoBackupMaxCount";

    // ------------------------------------------------------------------ 时间档位定义
    private const int DefaultIntervalMinutes = 30;                   // 默认 30 分钟，与改造前行为一致
    private static readonly int[] AllowedIntervalMinutes = { 10, 20, 30 }; // 仅允许这三个档位

    // ------------------------------------------------------------------ 备份上限定义
    private const int UnlimitedBackupCount = 0;                      // 用 0 表示「无限」：不触发任何自动删除
    private const int DefaultMaxBackupCount = UnlimitedBackupCount;  // 默认无限＝升级前后行为一致，不会静默删掉你已有的备份
    private static readonly int[] AllowedMaxBackupCounts = { 20, 30, 40 }; // 有限档位（不含「无限」）

    // ------------------------------------------------------------------ 备份文件命名
    // 时间戳格式必须与 PerformSaveAndBackup 里的插值格式 "yyyyMMdd_HHmmss" 完全一致，
    // 否则文件会被判定为「非本工具生成的备份」，既不计数也不会被清理。
    private const string BackupTimestampFormat = "yyyyMMdd_HHmmss";  // 15 位
    private const int BackupTimestampLength = 15;

    // ------------------------------------------------------------------ 重复文件后缀（v2.3 新增）
    // Unity 的 AssetDatabase.GenerateUniqueAssetPath 与「资源管理器里复制粘贴」都会给重名文件加后缀：
    //   Unity      ："场景_20261029_220024 1.unity"      → " 序号"
    //   英文 Windows："场景_20261029_220024 (1).unity"    → " (1)"
    //   中文 Windows："场景_20261029_220024 - 副本 (2).unity" → " - 副本 (2)"
    // 这些文件同样是本工具产生的备份（内容一致、只是同名冲突时被系统改名），
    // 旧版因为「时间戳必须在末尾」把它们全漏掉了 —— 这正是「实际 23 个、只数出 8 个」的原因。
    // 现在解析时间戳前先把这些后缀逐层剥掉。
    private static readonly Regex[] DuplicateSuffixPatterns =
    {
        new Regex(@"\s+\d+$", RegexOptions.CultureInvariant),                                  // " 1"
        new Regex(@"\s*[\(（]\d+[\)）]$", RegexOptions.CultureInvariant),                        // " (1)" / "（1）"
        new Regex(@"\s*-\s*副本(?:\s*[\(（]\d+[\)）])?$", RegexOptions.CultureInvariant)         // " - 副本" / " - 副本 (2)"
    };

    // ------------------------------------------------------------------ 菜单路径
    // 挂在 Unity 内置的 Tools 主菜单下（不占用自定义主菜单），
    // 与工程内其他编辑器工具并列放在同一处，打开时少一层菜单浮层。
    // v2.8：对外显示名改回中文「自动备份工具」（v2.7 曾改为工具名 AutoSaveAndBackup）。
    // 这里只改菜单字符串本身，常量名 MenuRoot 不变。
    private const string MenuRoot = "Tools/自动备份工具/";
    // v2.6：子菜单由「自动备份间隔」更名为「备份场景」，总开关「自动备份场景」移入其最顶部。
    // 注意：ToggleMenuPath 现在依赖 IntervalMenuRoot，因此必须先声明 IntervalMenuRoot。
    private const string IntervalMenuRoot = MenuRoot + "备份场景/";                   // 场景开关 + 三档间隔
    private const string ToggleMenuPath = IntervalMenuRoot + "自动备份场景";          // 总开关（仍带 ✓）
    private const string Interval10MenuPath = IntervalMenuRoot + "10 分钟";
    private const string Interval20MenuPath = IntervalMenuRoot + "20 分钟";
    private const string Interval30MenuPath = IntervalMenuRoot + "30 分钟";
    private const string MaxCountMenuRoot = MenuRoot + "备份上限/";                    // 备份上限子菜单
    // v2.5：v2.3 的两个独立入口「立即按上限清理」「备份识别自检（只读）」已合并为「识别并清理」，
    // 并从顶层移入本子菜单的最顶部 —— 与「上限设多少」放在一起，语义上更连贯。
    private const string RecognizeAndCleanMenuPath = MaxCountMenuRoot + "识别并清理";
    private const string MaxCount20MenuPath = MaxCountMenuRoot + "20 个";
    private const string MaxCount30MenuPath = MaxCountMenuRoot + "30 个";
    private const string MaxCount40MenuPath = MaxCountMenuRoot + "40 个";
    private const string MaxCountUnlimitedMenuPath = MaxCountMenuRoot + "无限";
    private const string DiagnosticsMenuPath = MenuRoot + "诊断信息";                   // 管线/状态诊断
    // v2.9：诊断窗口里的「菜单位置」一行已删除，MenuGroupPathForDisplay 常量随之移除（不再有引用）。

    // ------------------------------------------------------------------ 运行时状态
    private static DateTime lastBackupTime;
    private static DateTime editorStartTime;
    private static bool isPlayModeEndedRecently = false;
    private static bool wasInPlayMode = false;

    // ================================================================== 配置读写
    private static bool enableAutoBackup
    {
        get { return EditorPrefs.GetBool(EnableAutoBackupKey, false); }
        set { EditorPrefs.SetBool(EnableAutoBackupKey, value); }
    }

    /// <summary>当前保存间隔（分钟）。只允许 10 / 20 / 30，非法值回落到默认 30。</summary>
    private static int saveIntervalMinutes
    {
        get
        {
            int minutes = EditorPrefs.GetInt(SaveIntervalMinutesKey, DefaultIntervalMinutes);
            return IsAllowedInterval(minutes) ? minutes : DefaultIntervalMinutes;
        }
        set
        {
            int minutes = IsAllowedInterval(value) ? value : DefaultIntervalMinutes;
            EditorPrefs.SetInt(SaveIntervalMinutesKey, minutes);
        }
    }

    /// <summary>当前保存间隔（秒）。原 const 常量改为派生值，判断逻辑本身不变。</summary>
    private static int saveIntervalSeconds
    {
        get { return saveIntervalMinutes * 60; }
    }

    private static bool IsAllowedInterval(int minutes)
    {
        for (int i = 0; i < AllowedIntervalMinutes.Length; i++)
        {
            if (AllowedIntervalMinutes[i] == minutes) return true;
        }
        return false;
    }

    /// <summary>
    /// 备份数量上限。取值 20 / 30 / 40 / 0（0＝无限）。非法值回落到默认值（无限）。
    /// </summary>
    private static int maxBackupCount
    {
        get
        {
            int count = EditorPrefs.GetInt(MaxBackupCountKey, DefaultMaxBackupCount);
            return IsAllowedMaxCount(count) ? count : DefaultMaxBackupCount;
        }
        set
        {
            int count = IsAllowedMaxCount(value) ? value : DefaultMaxBackupCount;
            EditorPrefs.SetInt(MaxBackupCountKey, count);
        }
    }

    private static bool IsAllowedMaxCount(int count)
    {
        if (count == UnlimitedBackupCount) return true;   // 无限
        for (int i = 0; i < AllowedMaxBackupCounts.Length; i++)
        {
            if (AllowedMaxBackupCounts[i] == count) return true;
        }
        return false;
    }

    /// <summary>上限的展示文案，用于日志与诊断弹窗，保证「无限」不会显示成 0。</summary>
    private static string maxBackupCountText
    {
        get
        {
            int count = maxBackupCount;
            return count == UnlimitedBackupCount ? "无限" : count + " 个";
        }
    }

    // ================================================================== 初始化
    static AutoSaveAndBackup()
    {
        // v2.7：必须先迁移旧配置键，再读取任何配置，否则升级瞬间会被当成「从未设置过」而回落默认值。
        MigrateLegacyPrefs();

        // 确保备份目录存在
        if (!Directory.Exists(backupPath))
        {
            Directory.CreateDirectory(backupPath);
        }

        // 初始化时间
        editorStartTime = DateTime.Now;
        string lastBackupTimeString = EditorPrefs.GetString(LastBackupTimeKey, "");
        if (!string.IsNullOrEmpty(lastBackupTimeString) && DateTime.TryParse(lastBackupTimeString, out DateTime parsedTime))
        {
            lastBackupTime = parsedTime;
        }
        else
        {
            lastBackupTime = DateTime.MinValue; // 从未备份过
        }

        // 开始协程进行定时保存
        EditorApplication.update += UpdateCheck;

        // 初始化菜单勾选状态
        RefreshMenuChecks();

        if (enableAutoBackup)
        {
            Debug.LogError("自动保存场景并备份已开启（" + saveIntervalMinutes + "分钟保存并备份一次，备份上限：" + maxBackupCountText + "，备份路径：Assets/_Temp/），如果不需要，在菜单栏 Tools>自动备份工具>备份场景>自动备份场景 关闭功能。");
        }
    }

    /// <summary>
    /// v2.7：把 v2.6 及以前的旧配置键一次性搬到带 "AutoSaveAndBackup." 前缀的新键上。
    /// 迁移规则：
    ///   · 只在「新键不存在」时迁移 —— 一旦已用过 v2.7，新键就存在，之后旧键再也不会覆盖新设置；
    ///   · 旧键不删除，万一要回滚到 v2.6，原配置依然在；
    ///   · 迁移只是复制，不改变任何取值语义（开关仍是 bool、间隔与上限仍是 int）。
    /// 因此升级后你的「是否开启 / 间隔档位 / 备份上限 / 上次备份时间」全部保持不变。
    /// </summary>
    private static void MigrateLegacyPrefs()
    {
        int migrated = 0;

        if (!EditorPrefs.HasKey(EnableAutoBackupKey) && EditorPrefs.HasKey(LegacyEnableAutoBackupKey))
        {
            EditorPrefs.SetBool(EnableAutoBackupKey, EditorPrefs.GetBool(LegacyEnableAutoBackupKey, false));
            migrated++;
        }

        if (!EditorPrefs.HasKey(SaveIntervalMinutesKey) && EditorPrefs.HasKey(LegacySaveIntervalMinutesKey))
        {
            EditorPrefs.SetInt(SaveIntervalMinutesKey,
                EditorPrefs.GetInt(LegacySaveIntervalMinutesKey, DefaultIntervalMinutes));
            migrated++;
        }

        if (!EditorPrefs.HasKey(MaxBackupCountKey) && EditorPrefs.HasKey(LegacyMaxBackupCountKey))
        {
            EditorPrefs.SetInt(MaxBackupCountKey,
                EditorPrefs.GetInt(LegacyMaxBackupCountKey, DefaultMaxBackupCount));
            migrated++;
        }

        if (!EditorPrefs.HasKey(LastBackupTimeKey) && EditorPrefs.HasKey(LegacyLastBackupTimeKey))
        {
            EditorPrefs.SetString(LastBackupTimeKey, EditorPrefs.GetString(LegacyLastBackupTimeKey, ""));
            migrated++;
        }

        if (!EditorPrefs.HasKey(EditorStartTimeKey) && EditorPrefs.HasKey(LegacyEditorStartTimeKey))
        {
            EditorPrefs.SetString(EditorStartTimeKey, EditorPrefs.GetString(LegacyEditorStartTimeKey, ""));
            migrated++;
        }

        if (migrated > 0)
        {
            Debug.Log("[AutoSaveAndBackup] 已把 " + migrated + " 项旧配置迁移到 " + PrefPrefix +
                      "* 键下，原有设置值保持不变。");
        }
    }

    // ================================================================== 菜单：备份场景 > 自动备份场景（总开关）
    // v2.6：从顶层移入「备份场景」子菜单最顶部，priority 2010。
    //   · 与下方三档间隔（2025-2027）相差 15（≥11）→ Unity 自动画一条细分隔线；
    //   · 父菜单「备份场景」的优先级取子项最小值 2010，与「备份上限」(2020) 相差 10 → 顶层不出线，
    //     保持 v2.4 之前那种紧凑的顶层观感。
    [MenuItem(ToggleMenuPath, true)]
    private static bool ToggleAutoBackupValidate()
    {
        Menu.SetChecked(ToggleMenuPath, enableAutoBackup);
        return true;
    }

    [MenuItem(ToggleMenuPath, false, 2010)]
    private static void ToggleAutoBackup()
    {
        enableAutoBackup = !enableAutoBackup;
        string message = enableAutoBackup
            ? "自动保存并备份场景功能已启用（间隔 " + saveIntervalMinutes + " 分钟）"
            : "自动保存并备份场景功能已关闭";
        if (EditorUtility.DisplayDialog("自动备份工具", message, "OK"))
        {
        }
    }

    // ================================================================== 菜单：备份场景 > 三档保存间隔
    [MenuItem(Interval10MenuPath, false, 2025)]
    private static void SetInterval10() { SetInterval(10); }

    [MenuItem(Interval20MenuPath, false, 2026)]
    private static void SetInterval20() { SetInterval(20); }

    [MenuItem(Interval30MenuPath, false, 2027)]
    private static void SetInterval30() { SetInterval(30); }

    private static void SetInterval(int minutes)
    {
        saveIntervalMinutes = minutes;
        RefreshMenuChecks();
        Debug.Log("[AutoSaveAndBackup] 保存间隔已设置为 " + saveIntervalMinutes + " 分钟。");
    }

    // ================================================================== 菜单：备份上限（含「识别并清理」）
    // 排序说明：本子菜单的 priority 分两层：
    //   · 「识别并清理」2020 —— 置顶；
    //   · 四个数量项 2040-2043。
    //   两者相差 20，按 Unity 官方规则（priority 相差 **11 或以上** 才画分隔线，
    //   100 与 110 无线、101 与 112 有线），Unity 会自动在「识别并清理」与数量项之间
    //   画出一条细横线。MenuItem 本身没有手动插入分隔线的 API，这是唯一可靠的做法。
    //   父菜单「备份上限」的优先级取本组最小值 2020，因此顶层仍排在
    //   「备份场景」(2010 段) 之后、「诊断信息」(2030) 之前，位置未变。
    [MenuItem(MaxCount20MenuPath, false, 2040)]
    private static void SetMaxCount20() { SetMaxBackupCount(20); }

    [MenuItem(MaxCount30MenuPath, false, 2041)]
    private static void SetMaxCount30() { SetMaxBackupCount(30); }

    [MenuItem(MaxCount40MenuPath, false, 2042)]
    private static void SetMaxBackupCount40() { SetMaxBackupCount(40); }

    [MenuItem(MaxCountUnlimitedMenuPath, false, 2043)]
    private static void SetMaxCountUnlimited() { SetMaxBackupCount(UnlimitedBackupCount); }

    private static void SetMaxBackupCount(int count)
    {
        maxBackupCount = count;
        RefreshMenuChecks();
        Debug.Log("[AutoSaveAndBackup] 备份上限已设置为 " + maxBackupCountText + "。");

        if (count == UnlimitedBackupCount) return;

        // v2.3：设置上限时如果已经超限，直接问要不要立刻清理。
        // 旧版只打一条 LogWarning，等着「下一次备份完成」，而那次备份可能几十分钟后才发生，
        // 用户改完上限马上打开诊断窗口，看到的仍然是「未超限 / 数量没变」，自然认为上限没生效。
        int existed = CollectBackupFiles().Count;
        if (existed <= count) return;

        int needRemove = existed - count;
        bool cleanNow = EditorUtility.DisplayDialog(
            "自动备份工具 · 备份上限",
            "上限已设置为 " + count + " 个。\n\n" +
            "备份目录：" + backupPath + "\n" +
            "当前备份：" + existed + " 个\n" +
            "超过新上限：" + needRemove + " 个\n\n" +
            "是否立即删除最旧的 " + needRemove + " 个，把数量降到 " + count + " 个？\n" +
            "（选「稍后」则在下一次自动备份完成时清理）",
            "立即清理", "稍后");

        if (cleanNow)
        {
            EnforceBackupLimit(null);
        }
        else
        {
            Debug.LogWarning("[AutoSaveAndBackup] 当前已有 " + existed + " 个备份，超过新上限 " + count +
                             " 个。下一次备份完成后会按时间从旧到新删除最旧的 " + needRemove + " 个，最终保留 " + count + " 个。");
        }
    }

    // ================================================================== 菜单：备份上限 > 识别并清理
    /// <summary>
    /// v2.4：把 v2.3 的「备份识别自检（只读）」与「立即按上限清理」合并成一次操作。
    /// v2.5：从顶层移入「备份上限」子菜单，并置于其最顶部（priority 2020，与数量项相差 20 → 自动分隔线）。
    /// 执行顺序严格分三步，保证「先看清、再动手」：
    ///   ① 只读扫描：目录内 .unity 总数、识别为备份的数量、未识别数量，以及每个文件的
    ///      ✓（解析出备份时间）/ ✗（找不到时间戳）逐条打到 Console —— 这一步不改动任何文件；
    ///   ② 不删的情形：上限为「无限」或数量未超限时，只弹一个信息框给结论，直接结束；
    ///   ③ 确认后清理：超限时弹一次确认框（写明删几个、保留几个），点「取消」＝纯只读自检，
    ///      点确认才调用 EnforceBackupLimit 按备份时间从旧到新删除，结束后再复查一次实际数量。
    /// </summary>
    [MenuItem(RecognizeAndCleanMenuPath, false, 2020)]
    private static void RecognizeAndClean()
    {
        const string title = "自动备份工具 · 识别并清理";

        // ---------- 第 ① 步：只读扫描，先把结论摆出来 ----------
        int totalUnityFiles;
        List<string> unrecognized;
        List<KeyValuePair<DateTime, string>> backups = CollectBackupFiles(out totalUnityFiles, out unrecognized);
        int backupCount = backups.Count;
        int limit = maxBackupCount;

        LogRecognitionResult(totalUnityFiles, backups, unrecognized);   // 纯日志，无任何副作用

        string countSummary =
            "目录内 .unity 文件：" + totalUnityFiles + " 个\n" +
            "识别为备份：" + backupCount + " 个\n" +
            (unrecognized.Count > 0 ? "未识别（不计入、不会删除）：" + unrecognized.Count + " 个\n" : "");

        // ---------- 第 ② 步：不需要删除的两种情形，只报告不动手 ----------
        if (limit == UnlimitedBackupCount)
        {
            EditorUtility.DisplayDialog(title,
                countSummary + "\n当前上限为「无限」，不会删除任何备份。\n" +
                "（逐文件判定结果已输出到 Console）", "OK");
            return;
        }

        if (backupCount <= limit)
        {
            EditorUtility.DisplayDialog(title,
                countSummary + "\n当前上限：" + limit + " 个，未超限，无需清理。\n" +
                "（逐文件判定结果已输出到 Console）", "OK");
            return;
        }

        // ---------- 第 ③ 步：超限，确认后按备份时间从旧到新删除 ----------
        int needRemove = backupCount - limit;
        bool confirmed = EditorUtility.DisplayDialog(title,
            "备份目录：" + backupPath + "\n" +
            countSummary + "\n" +
            "当前上限：" + limit + " 个\n" +
            "将删除最旧的 " + needRemove + " 个，保留最新的 " + limit + " 个。\n\n" +
            "删除判定依据：文件名内嵌的备份时间，从旧到新。\n" +
            "点「取消」＝只看不改，不会删除任何文件。",
            "删除 " + needRemove + " 个", "取消");

        if (!confirmed)
        {
            Debug.Log("[AutoSaveAndBackup] 已取消清理，未删除任何文件。识别结果见上方 [AutoSaveAndBackup · 识别] 日志。");
            return;
        }

        EnforceBackupLimit(null);

        // 收尾复查：用实际扫描结果说话，不按「应该剩几个」推算
        int totalAfter;
        List<string> unrecognizedAfter;
        List<KeyValuePair<DateTime, string>> after = CollectBackupFiles(out totalAfter, out unrecognizedAfter);
        Debug.Log("[AutoSaveAndBackup · 识别] 清理完成：当前备份 " + after.Count + " 个（上限 " + limit + " 个，" +
                  "目录内 .unity 共 " + totalAfter + " 个）");
    }

    /// <summary>
    /// 把识别结果逐条输出到 Console（只读：不创建、不移动、不删除任何文件）。
    /// 合并前这是「备份识别自检（只读）」的全部内容，现在作为「识别并清理」的第 ① 步保留。
    /// </summary>
    private static void LogRecognitionResult(int totalUnityFiles,
        List<KeyValuePair<DateTime, string>> backups, List<string> unrecognized)
    {
        Debug.Log("[AutoSaveAndBackup · 识别] 备份目录：" + Path.GetFullPath(backupPath) +
                  "（存在：" + Directory.Exists(backupPath) + "）");
        Debug.Log("[AutoSaveAndBackup · 识别] 目录内 .unity 总数：" + totalUnityFiles +
                  "　识别为备份：" + backups.Count + "　未识别：" + unrecognized.Count);

        for (int i = 0; i < backups.Count; i++)
        {
            Debug.Log("[AutoSaveAndBackup · 识别] ✓ " + Path.GetFileName(backups[i].Value) +
                      "　→ 备份时间 " + backups[i].Key.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        for (int i = 0; i < unrecognized.Count; i++)
        {
            Debug.LogWarning("[AutoSaveAndBackup · 识别] ✗ " + unrecognized[i] +
                             ".unity　→ 文件名中找不到 " + BackupTimestampFormat + " 形式的时间戳，不计入备份、不会被删除");
        }

        if (totalUnityFiles == 0)
        {
            Debug.LogWarning("[AutoSaveAndBackup · 识别] 该目录下没有任何 .unity 文件，请先确认备份路径是否正确。");
        }
    }

    /// <summary>同步所有菜单项的勾选状态。</summary>
    private static void RefreshMenuChecks()
    {
        int minutes = saveIntervalMinutes;
        int maxCount = maxBackupCount;
        Menu.SetChecked(ToggleMenuPath, enableAutoBackup);
        Menu.SetChecked(Interval10MenuPath, minutes == 10);
        Menu.SetChecked(Interval20MenuPath, minutes == 20);
        Menu.SetChecked(Interval30MenuPath, minutes == 30);
        Menu.SetChecked(MaxCount20MenuPath, maxCount == 20);
        Menu.SetChecked(MaxCount30MenuPath, maxCount == 30);
        Menu.SetChecked(MaxCount40MenuPath, maxCount == 40);
        Menu.SetChecked(MaxCountUnlimitedMenuPath, maxCount == UnlimitedBackupCount);
    }

    // ================================================================== 菜单：诊断信息
    // priority 2030：固定为本分组的最底部一项。
    [MenuItem(DiagnosticsMenuPath, false, 2030)]
    private static void ShowDiagnostics()
    {
        string pipelineName = GetRenderPipelineName();
        string lastBackupText = (lastBackupTime == DateTime.MinValue)
            ? "从未备份"
            : lastBackupTime.ToString("yyyy-MM-dd HH:mm:ss");

        List<string> unrecognized;
        List<KeyValuePair<DateTime, string>> backups = CollectBackupFiles(out _, out unrecognized);
        int backupCount = backups.Count;
        int limit = maxBackupCount;

        string limitLine;
        if (limit == UnlimitedBackupCount)
        {
            limitLine = "无限（不自动删除）";
        }
        else if (backupCount > limit)
        {
            limitLine = limit + " 个（已超出 " + (backupCount - limit) + " 个，" +
                        (enableAutoBackup ? "可点「备份上限 > 识别并清理」或等下次备份" : "总开关已关闭，不会自动清理") + "）";
        }
        else
        {
            limitLine = limit + " 个（还可再存 " + (limit - backupCount) + " 个）";
        }

        string unrecognizedLine = "";
        if (unrecognized.Count > 0)
        {
            int show = Math.Min(3, unrecognized.Count);
            unrecognizedLine = "未计入的文件：" + unrecognized.Count + " 个（例：" +
                               string.Join("、", unrecognized.GetRange(0, show).ToArray()) + "）\n";
        }

        // v2.9 精简：删掉「菜单位置 / 当前备份数量 / 绝对路径 / 计数口径 / 文件名形如…」，
        // 只保留「当前状态」本身。逐文件核对改由菜单「识别并清理」的 Console 日志承担。
        string info =
            "渲染管线：" + pipelineName + "\n" +
            "自动备份开关：" + (enableAutoBackup ? "已开启" : "已关闭") + "\n" +
            "保存间隔：" + saveIntervalMinutes + " 分钟\n" +
            "备份上限：" + limitLine + "\n" +
            "上次备份：" + lastBackupText + "\n" +
            "备份目录：" + backupPath + "（" + (Directory.Exists(backupPath) ? "已存在" : "不存在") + "）\n" +
            unrecognizedLine + "\n" +
            "说明：本工具只做场景保存与文件拷贝，与渲染管线无关，BRP / URP / HDRP 均可直接使用。";

        // v2.9 追加：改用自绘模态窗口，左侧图标为签名图形（原生 DisplayDialog 的 Logo 换不掉）。
        // 弹窗版式与内容不变，info 文本与此前完全一致。
        AutoSaveAndBackupDiagnosticsWindow.Show(info);
    }

    /// <summary>
    /// 获取当前工程实际生效的渲染管线名称。
    /// GraphicsSettings.currentRenderPipeline 属于引擎核心模块（UnityEngine.CoreModule），
    /// 不依赖 URP/HDRP 包，因此不会让本脚本产生管线包依赖。Unity 2019.3+ 可用。
    /// </summary>
    private static string GetRenderPipelineName()
    {
        UnityEngine.Rendering.RenderPipelineAsset rpAsset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        if (rpAsset == null) return "Built-in Render Pipeline (BRP)";
        return rpAsset.GetType().Name + "（" + rpAsset.name + "）";
    }

    // ================================================================== 定时检查（逻辑保持原样）
    private static void UpdateCheck()
    {
        if (EditorApplication.isPlaying)
        {
            wasInPlayMode = true;
            isPlayModeEndedRecently = false;
        }
        else if (wasInPlayMode && !isPlayModeEndedRecently)
        {
            wasInPlayMode = false;
            isPlayModeEndedRecently = true;
        }
        else if (isPlayModeEndedRecently)
        {
            TimeSpan timeSincePlayModeEnded = DateTime.Now - editorStartTime;
            if (timeSincePlayModeEnded.TotalSeconds >= postPlayModeDelaySeconds)
            {
                isPlayModeEndedRecently = false;
            }
        }

        if (!EditorApplication.isPlaying && !isPlayModeEndedRecently && enableAutoBackup)
        {
            TimeSpan timeSinceLastBackup = DateTime.Now - lastBackupTime;
            if (timeSinceLastBackup.TotalSeconds >= saveIntervalSeconds)
            {
                PerformSaveAndBackup();
                lastBackupTime = DateTime.Now;
                EditorPrefs.SetString(LastBackupTimeKey, lastBackupTime.ToString());
            }
        }
    }

    // ================================================================== 保存与备份（逻辑保持原样）
    private static void PerformSaveAndBackup()
    {
        var currentScene = EditorSceneManager.GetActiveScene();
        if (currentScene.IsValid())
        {
            string currentScenePath = currentScene.path;
            if (string.IsNullOrEmpty(currentScenePath))
            {
                // 未保存过的新场景（Untitled）：SaveScene 会弹保存框，File.Copy("") 会抛异常。
                // v2.3 提前拦掉，避免 Console 里出现「场景备份失败」这种没意义的报错。
                Debug.LogWarning("[AutoSaveAndBackup] 当前场景尚未保存到磁盘（Untitled），本次跳过备份。");
                return;
            }

            EditorSceneManager.SaveScene(currentScene);
            Debug.Log("保存的场景: " + currentScenePath);

            string sceneFileName = Path.GetFileName(currentScenePath);
            if (sceneFileName != null)
            {
                string backupFileName = $"{Path.GetFileNameWithoutExtension(sceneFileName)}_{DateTime.Now:yyyyMMdd_HHmmss}{Path.GetExtension(sceneFileName)}";
                string backupFilePath = Path.Combine(backupPath, backupFileName);

                try
                {
                    File.Copy(currentScenePath, backupFilePath, true);
                    Debug.Log("场景备份到：" + backupFilePath);
                    AssetDatabase.Refresh();

                    // 衔接点：本次备份确认成功后，才执行「备份上限」清理。
                    // 清理过程内部已做容错，任何异常都不会影响已经完成的保存/备份。
                    EnforceBackupLimit(backupFilePath.Replace('\\', '/'));
                }
                catch (Exception e)
                {
                    Debug.LogError("场景备份失败: " + e.Message);
                }
            }
        }
        else
        {
            Debug.LogWarning("没有要保存和备份的有效场景");
        }
    }

    // ================================================================== 备份上限：清理逻辑
    /// <summary>
    /// 若备份数量超过上限，按备份时间「从旧到新」删除最旧的备份，直到数量回到上限以内。
    /// 上限为「无限」时直接返回，不触发任何删除。
    /// 正常稳态下每次只会删 1 个（新增 1 个后超限 1 个）；
    /// 只有当你把上限调小、而历史备份已经超过新上限时，才会一次删到上限以内，
    /// 否则数量永远无法回落到上限之下。
    /// v2.3 起也可由菜单（v2.4 合并为「识别并清理」）直接调用（此时 justCreatedAssetPath 传 null）。
    /// </summary>
    /// <param name="justCreatedAssetPath">本次刚生成的备份路径，永不删除（防系统时间回拨时误删新备份）。</param>
    private static void EnforceBackupLimit(string justCreatedAssetPath)
    {
        int limit = maxBackupCount;
        if (limit == UnlimitedBackupCount) return;   // 无限：不触发任何自动删除

        List<KeyValuePair<DateTime, string>> backups = CollectBackupFiles();   // 已按时间从旧到新排序
        if (backups.Count <= limit) return;

        int needRemove = backups.Count - limit;
        int removed = 0;
        int failed = 0;

        // 旧版用 for (i < needRemove) 固定次数，一旦中途跳过「刚生成的那份」就会少删一个，
        // 数量停在 limit+1 且下次还要再删。改成「按实际删除成功数计数」。
        for (int i = 0; i < backups.Count && removed < needRemove; i++)
        {
            string assetPath = backups[i].Value;

            // 系统时间被回拨时，新备份的时间戳可能反而最旧；保护它不被自己刚写完就删掉
            if (!string.IsNullOrEmpty(justCreatedAssetPath) && assetPath == justCreatedAssetPath)
            {
                Debug.LogWarning("[AutoSaveAndBackup] 系统时间疑似回拨，已跳过本次刚生成的备份：" + Path.GetFileName(assetPath));
                continue;
            }

            try
            {
                if (DeleteBackupAsset(assetPath))
                {
                    removed++;
                    Debug.Log("[AutoSaveAndBackup] 数量超限，已删除最旧备份：" + Path.GetFileName(assetPath) +
                              "（备份时间 " + backups[i].Key.ToString("yyyy-MM-dd HH:mm:ss") + "）");
                }
                else
                {
                    failed++;
                    Debug.LogWarning("[AutoSaveAndBackup] 删除失败（文件可能被占用）：" + assetPath);
                }
            }
            catch (Exception e)
            {
                failed++;
                // 单个删除失败不影响后续删除，也不影响本次备份结果
                Debug.LogWarning("[AutoSaveAndBackup] 删除旧备份失败：" + assetPath + "，" + e.Message);
            }
        }

        Debug.Log("[AutoSaveAndBackup] 原有 " + backups.Count + " 个备份（上限 " + limit + " 个），本次清理 " + removed +
                  " 个" + (failed > 0 ? "，失败 " + failed + " 个" : "") +
                  "，当前应为 " + (backups.Count - removed) + " 个。");
    }

    /// <summary>
    /// 收集 _Temp 中「由本工具生成」的备份，并按备份时间从旧到新排序。
    /// 备份时间取自文件名内嵌的时间戳（&lt;场景名&gt;_yyyyMMdd_HHmmss.unity）；
    /// 文件名里找不到该时间戳的文件视为他人文件，不参与计数、也绝不会被删除。
    /// 重名后缀（" 1" / " (1)" / " - 副本 (2)"）会先被剥掉再解析（v2.3）。
    /// 不用文件系统时间排序的原因：File.Copy 会把源场景的修改时间一并复制，
    /// 同一场景的多个备份 mtime 几乎相同，按它排序会删错对象。
    /// </summary>
    private static List<KeyValuePair<DateTime, string>> CollectBackupFiles()
    {
        int totalUnityFiles;
        List<string> unrecognized;
        return CollectBackupFiles(out totalUnityFiles, out unrecognized);
    }

    /// <summary>
    /// 同上，额外返回「目录内 .unity 总数」与「未能识别的文件名」，
    /// 供诊断窗口与只读自检展示计数口径（v2.3）。
    /// </summary>
    private static List<KeyValuePair<DateTime, string>> CollectBackupFiles(
        out int totalUnityFiles, out List<string> unrecognized)
    {
        var list = new List<KeyValuePair<DateTime, string>>();
        unrecognized = new List<string>();
        totalUnityFiles = 0;

        if (!Directory.Exists(backupPath)) return list;

        string[] files;
        try
        {
            // 用 AllDirectories：万一你在 _Temp 下按日期分了子文件夹，也不会漏计。
            // 只认 .unity，.meta 与其它资源一律不参与。
            files = Directory.GetFiles(backupPath, "*.unity", SearchOption.AllDirectories);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[AutoSaveAndBackup] 读取备份目录失败：" + e.Message);
            return list;
        }

        totalUnityFiles = files.Length;

        for (int i = 0; i < files.Length; i++)
        {
            string assetPath = files[i].Replace('\\', '/');   // AssetDatabase 只认正斜杠
            string nameWithoutExtension = Path.GetFileNameWithoutExtension(assetPath);

            DateTime backupTime;
            if (!TryParseBackupTime(nameWithoutExtension, out backupTime))
            {
                unrecognized.Add(nameWithoutExtension);        // 不是本工具的备份（或名字无法识别）
                continue;
            }

            list.Add(new KeyValuePair<DateTime, string>(backupTime, assetPath));
        }

        // 从旧到新；同一秒内（时间戳相同）按文件名兜底，保证顺序稳定可复现
        list.Sort((a, b) =>
        {
            int byTime = a.Key.CompareTo(b.Key);
            return byTime != 0 ? byTime : string.CompareOrdinal(a.Value, b.Value);
        });

        unrecognized.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// 从「&lt;场景名&gt;_yyyyMMdd_HHmmss[ 序号 / (1) / - 副本 (2)]」中解析备份时间。
    /// 先剥掉系统在重名时追加的后缀，再要求剩余部分以时间戳结尾（v2.3 修复点）。
    /// </summary>
    private static bool TryParseBackupTime(string fileNameWithoutExtension, out DateTime backupTime)
    {
        backupTime = DateTime.MinValue;
        if (string.IsNullOrEmpty(fileNameWithoutExtension)) return false;

        string name = StripDuplicateSuffix(fileNameWithoutExtension);
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Length <= BackupTimestampLength) return false;

        int stampStart = name.Length - BackupTimestampLength;
        if (name[stampStart - 1] != '_') return false;   // 时间戳前必须紧邻下划线

        string stamp = name.Substring(stampStart, BackupTimestampLength);
        return DateTime.TryParseExact(stamp, BackupTimestampFormat, CultureInfo.InvariantCulture,
                                      DateTimeStyles.None, out backupTime);
    }

    /// <summary>
    /// 逐层剥掉「重名后缀」：Unity 的 " 1"、Windows 的 " (1)"、" - 副本 (2)"。
    /// 最多剥 4 层（"x 1 (2) - 副本" 这类叠加情况），避免死循环。
    /// </summary>
    private static string StripDuplicateSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        string current = name;
        for (int guard = 0; guard < 4; guard++)
        {
            bool stripped = false;
            for (int i = 0; i < DuplicateSuffixPatterns.Length; i++)
            {
                Match match = DuplicateSuffixPatterns[i].Match(current);
                // m.Index > 0：不能把整个名字剥空（例如名字本身就叫 "副本 1"）
                if (match.Success && match.Index > 0)
                {
                    current = current.Substring(0, match.Index);
                    stripped = true;
                    break;
                }
            }
            if (!stripped) break;
        }
        return current;
    }

    /// <summary>
    /// 删除一个备份资产。优先用 AssetDatabase.DeleteAsset（连同 .meta 一起清掉，不留孤儿 meta），
    /// 失败时退化为直接删除文件。
    /// </summary>
    private static bool DeleteBackupAsset(string assetPath)
    {
        if (string.IsNullOrEmpty(assetPath)) return false;

        if (AssetDatabase.DeleteAsset(assetPath)) return true;

        bool deleted = false;
        if (File.Exists(assetPath))
        {
            File.Delete(assetPath);
            deleted = true;
        }

        string metaPath = assetPath + ".meta";
        if (File.Exists(metaPath)) File.Delete(metaPath);

        if (deleted) AssetDatabase.Refresh();
        return deleted;
    }
}

// =====================================================================================
// AutoSaveAndBackupDiagnosticsWindow —— 诊断信息弹窗（自绘模态窗口）
// -------------------------------------------------------------------------------------
// 为什么不用 EditorUtility.DisplayDialog：
//   它的图标固定是 Unity Logo，没有公开 API 能替换。本窗口按原生诊断框实测版式复刻
//   （客户区 579×278 物理像素、#F0F0F0 底色、正文 15px 黑字、右下角 111×31 蓝色描边圆角 OK 按钮），
//   左侧空白区 104×104 图标槽位不再画黑色方块底，直接绘制内置的纯黑签名图形（可见墨迹约 89×55），
//   水平居中于左侧空白区，垂直方向位于自上而下 1/3 高度处（槽位顶 ≈ 41 px、墨迹中心 y ≈ 93 px）。
// 图标来源：
//   .ai 里是两组矢量路径（偶奇填充 f*），已纵向翻转到正确朝向并导出为纯黑、透明背景的 SVG；
//   栅格化为 256×256 RGBA PNG（RGB 恒 0 纯黑，alpha = 墨迹覆盖率，背景完全透明）
//   后 Base64 内嵌在下面 IconPngBase64 里，运行时按 104×104 物理像素 1:1 绘制，保证清晰不糊。
// =====================================================================================
public class AutoSaveAndBackupDiagnosticsWindow : EditorWindow
{
    // ------------------------------------------------------------------ 版式常量（物理像素，1:1 对齐原生对话框实测）
    // 原生 EditorUtility.DisplayDialog 按物理像素绘制、不随 Editor 的 pixelsPerPoint 放大；
    // 本窗口同样锁定物理像素：客户区 579×278 px（加系统边框后外框 601×334 px，与本机原生实测完全一致）。
    // 原先把这些数值当「GUI 点」使用，在 pixelsPerPoint=1.75 的机器上被整体放大 1.75 倍，故改回按物理像素布局。
    private const string WindowTitle = "自动备份工具 · 诊断信息";
    private const float WindowWidth = 579f;      // 窗口客户区宽（物理像素）
    private const float PadBottom = 29f;         // 底部留白（OK 按钮下沿到客户区底边）
    private const float PadRight = 29f;          // 右侧留白（OK 按钮右沿到客户区右边）
    private const float IconSize = 104f;         // 图标槽位边长（左侧空白区水平居中、自上而下 1/3 处：墨迹约 89×55，原 64 的 1.6 倍）
    private const float IconCenterYRatio = 1f / 3f; // 图标中心在客户区高度的纵向比例：从上到下 1/3 处（居中时为 0.5）
    private const float TextLeft = 158f;         // 正文左边距（原生文字墨迹起点 x=158，也是左侧空白区的右边界）
    private const float TextWidth = 398f;        // 正文折行宽度（右边界 x=556，与原生一致）
    private const float TextTop = 17f;           // 正文首行距顶（墨迹落在 y=19）
    private const float LinePitch = 19f;         // 正文行距（原生每行 19px）
    private const float GapAboveButton = 30f;    // 正文末行到 OK 按钮顶部
    private const float ButtonWidth = 111f;
    private const float ButtonHeight = 31f;
    private const float TextFontSize = 15f;      // 正文字号（物理像素，与原生一致；运行时按 pp 换算成整数点）
    private const float ButtonRadius = 4f;       // OK 按钮圆角
    private const float ButtonBorder = 1f;       // OK 按钮描边粗细

    private const string RepositoryUrl = "https://github.com/clty04/AutoSaveAndBackup.git"; // 点击签名图形打开的仓库地址
    private const double LinkOpenCooldownSeconds = 1.5d; // 防止连续点击重复打开多个浏览器窗口
    private const float IconHoverAlpha = 0.55f;          // 鼠标悬停时签名图形的透明度（降低透明度形成变暗/变淡反馈）

    private static readonly Color32 BodyColor = new Color32(240, 240, 240, 255);          // #F0F0F0
    private static readonly Color32 InkColor = new Color32(0, 0, 0, 255);
    private static readonly Color32 BtnFillNormal = new Color32(253, 253, 253, 255);      // #FDFDFD
    private static readonly Color32 BtnFillHover = new Color32(229, 241, 251, 255);       // #E5F1FB
    private static readonly Color32 BtnFillPressed = new Color32(204, 228, 247, 255);     // #CCE4F7
    private static readonly Color32 BtnBorderColor = new Color32(0, 120, 212, 255);       // #0078D4

    // 内嵌图标母版：256×256 RGBA PNG。RGB 恒为 0（纯黑），alpha 为签名墨迹覆盖率，
    // 其余像素 alpha=0（完全透明，无任何底色/矩形/方块）。内容为居中、正向的签名，
    // 横向占 86%，原始宽高比 1.622:1（不拉伸）。由内置签名矢量图（纵向翻转校正后）栅格化而来。
    private static readonly string[] IconPngBase64 =
    {
        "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",
    };

    private string message = string.Empty;
    private float contentHeight;                 // 客户区高度（物理像素）

    private GUIStyle textStyle;
    private GUIStyle okTextStyle;

    private Texture2D iconTexture;
    private int iconPixelSize;

    private Texture2D btnNormal;
    private Texture2D btnHover;
    private Texture2D btnPressed;
    private int btnPixelWidth;
    private int btnPixelHeight;

    private bool okHover;
    private bool okPressed;
    private bool heightChecked;
    private bool iconHover;
    private bool iconPressed;
    private static bool linkLaunching;
    private static double lastLinkLaunchTime = -1d;

    // ------------------------------------------------------------------ 入口
    /// <summary>以模态方式显示诊断信息弹窗。调用会阻塞到窗口关闭（与原 DisplayDialog 一致）。</summary>
    public static void Show(string info)
    {
        AutoSaveAndBackupDiagnosticsWindow w = CreateInstance<AutoSaveAndBackupDiagnosticsWindow>();
        w.message = info ?? string.Empty;
        float pp = Mathf.Max(0.5f, EditorGUIUtility.pixelsPerPoint);
        w.InitLayout(pp);

        // 布局常量是物理像素，EditorWindow.position / minSize / maxSize 的单位是 GUI 点（物理像素 = 点 × pp），
        // 所以这里除以 pp，让窗口在屏幕上的像素尺寸与原生对话框一致，不随 pixelsPerPoint 放大。
        float wPt = WindowWidth / pp;
        float hPt = w.contentHeight / pp;
        Rect main = GetMainWindowRect();
        w.position = new Rect(
            Mathf.Round(main.x + (main.width - wPt) * 0.5f),
            Mathf.Round(main.y + (main.height - hPt) * 0.5f),
            wPt, hPt);
        w.minSize = new Vector2(wPt, hPt);
        w.maxSize = new Vector2(wPt, hPt);

        w.ShowModalUtility();
        DestroyImmediate(w);
    }

    /// <summary>
    /// 取 Unity 编辑器主窗口在屏幕空间的矩形，用于把弹窗居中到主窗口上。
    /// GetMainWindowPosition 是内部 API，用反射调用；取不到时退回主屏居中。
    /// </summary>
    private static Rect GetMainWindowRect()
    {
        try
        {
            MethodInfo m = typeof(EditorGUIUtility).GetMethod("GetMainWindowPosition",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (m != null)
            {
                object r = m.Invoke(null, null);
                if (r is Rect) return (Rect)r;
            }
        }
        catch
        {
            // 反射失败不影响弹窗，走下面的兜底
        }
        Resolution res = Screen.currentResolution;
        return new Rect(0f, 0f, res.width, res.height);
    }

    // ------------------------------------------------------------------ 初始化
    private void OnEnable()
    {
        wantsMouseMove = true;   // 需要收到 MouseMove 才能刷新按钮悬停态
    }

    private void InitLayout(float pp)
    {
        EnsureStyles(pp);
        titleContent = new GUIContent(WindowTitle);
        // 用 CalcHeight 量实际行数，再按固定行距 19px 计算高度（不直接累加 CalcHeight，避免不同 DPI 下小数误差）。
        float textHeight = textStyle.CalcHeight(new GUIContent(message), TextWidth / pp);
        float oneLineHeight = textStyle.CalcHeight(new GUIContent("国"), TextWidth / pp);
        int lines = Mathf.Max(1, Mathf.RoundToInt(textHeight / Mathf.Max(0.01f, oneLineHeight)));
        contentHeight = Mathf.Ceil(TextTop + lines * LinePitch + GapAboveButton + ButtonHeight + PadBottom);
    }

    private void EnsureStyles(float pp)
    {
        // GUIStyle.fontSize 是整数「点」，实际物理像素 = 点 × pp；按目标物理字号换算，保持与原生 15px 文字同大。
        int fontSize = Mathf.Max(1, Mathf.RoundToInt(TextFontSize / pp));
        if (textStyle == null)
        {
            textStyle = new GUIStyle(EditorStyles.label);
            textStyle.fontSize = fontSize;
            textStyle.wordWrap = true;
            textStyle.richText = false;
            textStyle.alignment = TextAnchor.UpperLeft;
            textStyle.clipping = TextClipping.Clip;
            textStyle.padding = new RectOffset(0, 0, 0, 0);
            textStyle.margin = new RectOffset(0, 0, 0, 0);
            ApplyInkColor(textStyle);
        }
        else if (textStyle.fontSize != fontSize)
        {
            textStyle.fontSize = fontSize;
        }
        if (okTextStyle == null)
        {
            okTextStyle = new GUIStyle(EditorStyles.label);
            okTextStyle.fontSize = fontSize;
            okTextStyle.wordWrap = false;
            okTextStyle.richText = false;
            okTextStyle.alignment = TextAnchor.MiddleCenter;
            okTextStyle.clipping = TextClipping.Clip;
            okTextStyle.padding = new RectOffset(0, 0, 0, 0);
            okTextStyle.margin = new RectOffset(0, 0, 0, 0);
            ApplyInkColor(okTextStyle);
        }
        else if (okTextStyle.fontSize != fontSize)
        {
            okTextStyle.fontSize = fontSize;
        }
    }

    /// <summary>
    /// 把样式所有交互状态（悬停 / 按下 / 聚焦 / 选中）的文字颜色都钉成纯黑。
    /// 之前只设了 normal：窗口开启 wantsMouseMove 后，鼠标移到文字上时 IMGUI 会用样式的 hover 状态取色
    ///（EditorStyles.label 的 hover 文字色是白/浅色），导致正文整段变白、看不清。
    /// </summary>
    private static void ApplyInkColor(GUIStyle style)
    {
        style.normal.textColor = InkColor;
        style.hover.textColor = InkColor;
        style.active.textColor = InkColor;
        style.focused.textColor = InkColor;
        style.onNormal.textColor = InkColor;
        style.onHover.textColor = InkColor;
        style.onActive.textColor = InkColor;
        style.onFocused.textColor = InkColor;
    }

    // ------------------------------------------------------------------ 资源（按物理像素 1:1 生成，不随 DPI 放大）
    private void EnsureResources()
    {
        // 贴图按物理像素原尺寸生成、绘制到同样物理像素大小的矩形里（1:1），在任意 DPI 下都与原生像素尺寸一致、不发虚。
        int wantIconPx = Mathf.Clamp(Mathf.RoundToInt(IconSize), 16, 256);
        if (iconTexture == null || iconPixelSize != wantIconPx)
        {
            if (iconTexture != null) DestroyImmediate(iconTexture);
            iconPixelSize = wantIconPx;
            iconTexture = BuildIconTexture(wantIconPx);
        }

        int bw = Mathf.Max(8, Mathf.RoundToInt(ButtonWidth));
        int bh = Mathf.Max(8, Mathf.RoundToInt(ButtonHeight));
        if (btnNormal == null || btnPixelWidth != bw || btnPixelHeight != bh)
        {
            DestroyButtonTextures();
            btnPixelWidth = bw;
            btnPixelHeight = bh;
            float radius = ButtonRadius;
            float border = Mathf.Max(1f, Mathf.RoundToInt(ButtonBorder));
            btnNormal = BuildButtonTexture(bw, bh, radius, border, BtnFillNormal);
            btnHover = BuildButtonTexture(bw, bh, radius, border, BtnFillHover);
            btnPressed = BuildButtonTexture(bw, bh, radius, border, BtnFillPressed);
        }
    }

    /// <summary>把 256×256 RGBA 母版（纯黑墨迹 + 透明背景）用「面积平均」降采样到 size×size，输出 RGBA32 纹理。</summary>
    private static Texture2D BuildIconTexture(int size)
    {
        byte[] png = Convert.FromBase64String(string.Concat(IconPngBase64));
        Texture2D master = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        master.hideFlags = HideFlags.HideAndDontSave;
        master.LoadImage(png, false);

        int sw = master.width, sh = master.height;
        Color32[] src = master.GetPixels32();
        Color32[] dst = new Color32[size * size];
        float fx = (float)sw / size, fy = (float)sh / size;

        for (int y = 0; y < size; y++)
        {
            float y0 = y * fy, y1 = y0 + fy;
            int iy0 = Mathf.FloorToInt(y0), iy1 = Mathf.Min(sh, Mathf.CeilToInt(y1));
            for (int x = 0; x < size; x++)
            {
                float x0 = x * fx, x1 = x0 + fx;
                int ix0 = Mathf.FloorToInt(x0), ix1 = Mathf.Min(sw, Mathf.CeilToInt(x1));
                float r = 0f, g = 0f, b = 0f, a = 0f, area = 0f;
                for (int sy = iy0; sy < iy1; sy++)
                {
                    float wy = Mathf.Min(y1, sy + 1) - Mathf.Max(y0, sy);
                    if (wy <= 0f) continue;
                    int row = sy * sw;
                    for (int sx = ix0; sx < ix1; sx++)
                    {
                        float wx = Mathf.Min(x1, sx + 1) - Mathf.Max(x0, sx);
                        if (wx <= 0f) continue;
                        float k = wx * wy;
                        Color32 c = src[row + sx];
                        r += c.r * k; g += c.g * k; b += c.b * k; a += c.a * k;
                        area += k;
                    }
                }
                if (area <= 0f)
                {
                    dst[y * size + x] = new Color32(0, 0, 0, 0);
                    continue;
                }
                dst[y * size + x] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(r / area), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(g / area), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(b / area), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(a / area), 0, 255));
            }
        }
        DestroyImmediate(master);

        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.SetPixels32(dst);
        tex.Apply(false, false);
        return tex;
    }

    /// <summary>生成 1 物理像素描边的圆角矩形按钮贴图（4×4 超采样抗锯齿）。</summary>
    private static Texture2D BuildButtonTexture(int w, int h, float radius, float border, Color32 fill)
    {
        const int SS = 4;
        Color32[] px = new Color32[w * h];
        float halfW = w * 0.5f, halfH = h * 0.5f;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int inside = 0, insideFill = 0;
                for (int sy = 0; sy < SS; sy++)
                {
                    float py = y + (sy + 0.5f) / SS;
                    for (int sx = 0; sx < SS; sx++)
                    {
                        float px_ = x + (sx + 0.5f) / SS;
                        float d = RoundedRectDistance(px_, py, halfW, halfH, radius);
                        if (d <= 0f) inside++;
                        if (d <= -border) insideFill++;
                    }
                }
                if (inside == 0)
                {
                    px[y * w + x] = new Color32(0, 0, 0, 0);
                    continue;
                }
                float inv = 1f / (SS * SS);
                float aAll = inside * inv;
                float aFill = insideFill * inv;
                float t = aAll > 0f ? Mathf.Clamp01(aFill / aAll) : 0f;
                px[y * w + x] = new Color32(
                    (byte)Mathf.RoundToInt(BtnBorderColor.r + (fill.r - BtnBorderColor.r) * t),
                    (byte)Mathf.RoundToInt(BtnBorderColor.g + (fill.g - BtnBorderColor.g) * t),
                    (byte)Mathf.RoundToInt(BtnBorderColor.b + (fill.b - BtnBorderColor.b) * t),
                    (byte)Mathf.RoundToInt(aAll * 255f));
            }
        }

        Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.SetPixels32(px);
        tex.Apply(false, false);
        return tex;
    }

    /// <summary>圆角矩形有符号距离：≤0 在矩形内。</summary>
    private static float RoundedRectDistance(float px, float py, float halfW, float halfH, float radius)
    {
        float qx = Mathf.Abs(px - halfW) - (halfW - radius);
        float qy = Mathf.Abs(py - halfH) - (halfH - radius);
        float ax = Mathf.Max(qx, 0f);
        float ay = Mathf.Max(qy, 0f);
        return Mathf.Sqrt(ax * ax + ay * ay) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
    }

    // ------------------------------------------------------------------ 绘制
    private void OnGUI()
    {
        float pp = Mathf.Max(0.5f, EditorGUIUtility.pixelsPerPoint);
        EnsureStyles(pp);
        EnsureResources();

        Event e = Event.current;

        // 保险：不同平台/版本的 EditorWindow 对「position / minSize 是否含系统标题栏」
        // 口径不一致。若实际可用高度比排版需要的矮，就按差值把窗口再撑高一次，
        // 保证正文末行与 OK 按钮永远完整可见（只需校正一次）。注意 position 是 GUI 点，需与 contentHeight/pp 比较。
        if (!heightChecked)
        {
            heightChecked = true;
            float wPt = WindowWidth / pp;
            float hPt = contentHeight / pp;
            if (position.height > 1f && position.height < hPt - 0.5f)
            {
                Vector2 target = new Vector2(wPt, hPt);
                minSize = target;
                maxSize = target;
                position = new Rect(position.x, position.y, target.x, target.y);
            }
        }

        // Enter / Esc 关闭（与原生信息弹窗一致）
        if (e.type == EventType.KeyDown &&
            (e.keyCode == KeyCode.Escape || e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
        {
            e.Use();
            Close();
            return;
        }

        EditorGUI.DrawRect(new Rect(0f, 0f, position.width, position.height), BodyColor);

        // 客户区实际物理像素尺寸，以及「物理像素 → GUI 点」的换算系数
        float widthPx = position.width * pp;
        float heightPx = position.height * pp;
        float inv = 1f / pp;

        // 左侧空白区（x ∈ [0, TextLeft) × 客户区全高）：水平居中，垂直方向位于自上而下 1/3 高度处（物理像素）
        // 槽位 104×104，母版墨迹占 86% 且居中 → 可见签名约 89×55；槽位顶 = heightPx/3 - 52 ≈ 41 px（278 高时），
        // 即墨迹中心落在 y≈93 px（客户区高度 1/3），左右各留 ~34 px，不溢出也不压正文
        if (iconTexture != null)
        {
            float iconX = (TextLeft - IconSize) * 0.5f;
            float iconY = heightPx * IconCenterYRatio - IconSize * 0.5f;
            Rect iconRect = SnapRect(new Rect(iconX * inv, iconY * inv, IconSize * inv, IconSize * inv), pp);

            // 悬停反馈：鼠标在图形内时切换手型光标并降低图形透明度；移出后恢复默认光标与原始亮度。
            bool hover = iconRect.Contains(e.mousePosition);
            if (hover != iconHover)
            {
                iconHover = hover;
                Repaint();
            }
            if (e.type == EventType.MouseLeaveWindow && iconHover)
            {
                iconHover = false;
                iconPressed = false;
                Repaint();
            }
            if (hover) EditorGUIUtility.AddCursorRect(iconRect, MouseCursor.Link);

            Color prevColor = GUI.color;
            GUI.color = hover ? new Color(1f, 1f, 1f, IconHoverAlpha) : Color.white;
            GUI.DrawTexture(iconRect, iconTexture, ScaleMode.StretchToFill, true);
            GUI.color = prevColor;

            HandleIconClick(iconRect, hover);
        }

        // 正文：x=158、折行宽 398、首行距顶 17（墨迹 y=19），均为物理像素
        GUI.Label(new Rect(TextLeft * inv, TextTop * inv, TextWidth * inv,
            Mathf.Max(1f, heightPx - TextTop) * inv), message, textStyle);

        // 右下角 OK 按钮：111×31 物理像素，距右 29、距底 29（贴底贴右，与原生一致）
        Rect okRect = SnapRect(new Rect(
            (WindowWidth - PadRight - ButtonWidth) * inv,
            (heightPx - PadBottom - ButtonHeight) * inv,
            ButtonWidth * inv, ButtonHeight * inv), pp);
        if (DrawOkButton(okRect)) Close();
    }

    /// <summary>
    /// 处理签名图形的点击：按下与抬起都落在图形内才算一次点击（光标与悬停态由 OnGUI 统一处理）。
    /// </summary>
    private void HandleIconClick(Rect iconRect, bool hover)
    {
        Event e = Event.current;

        if (e.type == EventType.MouseDown && e.button == 0 && hover)
        {
            iconPressed = true;
            e.Use();
            Repaint();
            return;
        }

        if (e.type == EventType.MouseUp && e.button == 0)
        {
            bool wasPressed = iconPressed;
            iconPressed = false;
            if (wasPressed)
            {
                e.Use();
                Repaint();
                if (hover) OpenRepository();
            }
        }
    }

    /// <summary>
    /// 调用系统默认浏览器打开仓库地址；带并发锁与冷却时间，避免连续点击弹出多个窗口。
    /// 浏览器启动失败时记录警告并在窗口内提示用户手动访问。
    /// </summary>
    private void OpenRepository()
    {
        double now = EditorApplication.timeSinceStartup;
        if (linkLaunching) return;
        if (lastLinkLaunchTime >= 0d && now - lastLinkLaunchTime < LinkOpenCooldownSeconds) return;

        linkLaunching = true;
        lastLinkLaunchTime = now;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = RepositoryUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[AutoSaveAndBackup] 无法打开默认浏览器：" + ex.Message + "\n请手动访问：" + RepositoryUrl);
            ShowNotification(new GUIContent("无法打开默认浏览器，请手动访问仓库地址"), 4.0);
        }
        finally
        {
            linkLaunching = false;
        }
    }

    private bool DrawOkButton(Rect rect)
    {
        Event e = Event.current;
        bool hover = rect.Contains(e.mousePosition);
        if (hover != okHover)
        {
            okHover = hover;
            Repaint();
        }

        if (e.type == EventType.Repaint)
        {
            Texture2D tex = (okPressed && hover) ? btnPressed : (hover ? btnHover : btnNormal);
            if (tex != null) GUI.DrawTexture(rect, tex, ScaleMode.StretchToFill, true);
            GUI.Label(rect, "OK", okTextStyle);
        }

        if (e.type == EventType.MouseDown && e.button == 0 && hover)
        {
            okPressed = true;
            e.Use();
            Repaint();
            return false;
        }

        if (e.type == EventType.MouseUp && e.button == 0)
        {
            bool wasPressed = okPressed;
            okPressed = false;
            if (wasPressed)
            {
                e.Use();
                Repaint();
                if (hover) return true;
            }
        }
        return false;
    }

    private static Rect SnapRect(Rect r, float pp)
    {
        return new Rect(
            Mathf.Round(r.x * pp) / pp,
            Mathf.Round(r.y * pp) / pp,
            Mathf.Round(r.width * pp) / pp,
            Mathf.Round(r.height * pp) / pp);
    }

    private void DestroyButtonTextures()
    {
        if (btnNormal != null) DestroyImmediate(btnNormal);
        if (btnHover != null) DestroyImmediate(btnHover);
        if (btnPressed != null) DestroyImmediate(btnPressed);
        btnNormal = null; btnHover = null; btnPressed = null;
    }

    private void OnDestroy()
    {
        if (iconTexture != null) DestroyImmediate(iconTexture);
        DestroyButtonTextures();
    }
}

#endif // UNITY_EDITOR
