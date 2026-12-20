# 自动备份工具 · AutoSaveAndBackup

> Unity 编辑器场景自动保存与定时备份工具：按设定间隔保存当前场景并生成带时间戳的备份副本，支持备份上限清理、手动识别清理和诊断信息弹窗。

![诊断信息窗口](docs/diagnostics-window.png)

## 项目简介

**自动备份工具（AutoSaveAndBackup）** 是一个单文件 Unity 编辑器扩展，用于降低场景编辑过程中的意外丢失风险：

- 按设定间隔自动保存当前场景，并复制到 `Assets/_Temp/` 生成带时间戳的备份；
- 备份数量超过上限时，按备份时间自动清理最旧副本；
- 提供「识别并清理」与「诊断信息」入口，备份判定结果与当前状态一目了然。

仅使用 Unity 内置编辑器 API 与 .NET 基础类库，不引入第三方包，Built-in（BRP）、URP、HDRP 通用。

<details>

<summary>功能特性</summary>

- **自动保存并备份**：由编辑器更新循环计时，到点保存当前场景并复制备份，无需手动操作。
- **三档间隔**：10 / 20 / 30 分钟，默认 30 分钟；总开关默认关闭。
- **可靠的备份识别**：备份命名为 `<场景名>_yyyyMMdd_HHmmss.unity`，时间取自文件名时间戳；自动识别 ` 1`、` (1)`、`（1）`、`- 副本` 等重名副本后缀，避免漏计。
- **上限管理**：可选 20 / 30 / 40 个或无限（默认无限）；超限时从旧到新清理，并保护刚生成的备份不被误删。
- **识别并清理**：先只读扫描并把逐文件 `✓ / ✗` 判定输出到 Console，再询问是否删除；点「取消」不改动任何文件。
- **场景保护**：未保存过的场景（Untitled）跳过备份并提示；播放模式下不触发自动备份。
- **诊断信息**：展示当前渲染管线、总开关、间隔、上限、上次备份时间和备份目录；自绘弹窗支持高 DPI 与悬停反馈。

</details>

<details>

<summary>环境要求</summary>

| 项目       | 要求                                                              |
| -------- | --------------------------------------------------------------- |
| Unity 版本 | 已实测 **Unity 2022.3.62f3c1（2022.3 LTS）**                         |
| 渲染管线     | BRP / URP / HDRP 均可，无管线耦合                                       |
| 放置位置     | 直接放在 `Assets/` 目录下即可（脚本整体以 `#if UNITY_EDITOR` 包裹，不进入 Player 构建） |
| 外部依赖     | 无，单个 C# 脚本即可运行                                                  |

</details>

<details>

<summary>目录结构</summary>

仓库结构：

```text
AutoSaveAndBackup/
├── Assets/
│   └── AutoSaveAndBackup.cs           # 工具全部源码（单文件）
├── docs/
│   └── diagnostics-window.png         # 诊断信息窗口预览
├── release/
│   └── v2.9/
│       └── AutoSaveAndBackup_v2.9.zip # 发行包
├── CHANGELOG.md                       # 更新日志
├── CONTRIBUTING.md                    # 贡献指南
├── LICENSE                            # MIT 许可证
└── README.md
```

发行包 `AutoSaveAndBackup_v2.9.zip` 解压后的结构：

```text
Assets/AutoSaveAndBackup.cs
README.md
使用介绍.html
```

运行时自动创建的备份目录为工程根目录下的 `Assets/_Temp/`。

</details>

<details>

<summary>安装</summary>

1. 将 `AutoSaveAndBackup_v2.9.zip` 解压到 Unity 工程根目录（与 `Assets/` 同级），确保脚本位于 `<工程根目录>/Assets` 目录下：
   ```text
   <工程根目录>/Assets/AutoSaveAndBackup.cs
   ```
2. 重新打开或切回 Unity，等待编译完成（Console 中不应出现 `error CS`）。
3. 在顶部菜单打开 **`Tools > 自动备份工具`**。

> 也可以只把 `AutoSaveAndBackup.cs` 复制到工程的 `Assets` 目录下，例如 `<工程根目录>/Assets/AutoSaveAndBackup.cs`。

</details>

<details>

<summary>使用说明</summary>

<details>

<summary>菜单结构</summary>

```text
Tools
└─ 自动备份工具
   ├─ 备份场景 ▸
   │    ├─ ✓ 自动备份场景            ← 总开关
   │    ├──────────────────────────  ← Unity 自动分隔线
   │    ├─ 10 分钟
   │    ├─ 20 分钟
   │    └─ 30 分钟
   ├─ 备份上限 ▸
   │    ├─ 识别并清理
   │    ├──────────────────────────  ← Unity 自动分隔线
   │    ├─ 20 个
   │    ├─ 30 个
   │    ├─ 40 个
   │    └─ 无限
   └─ 诊断信息
```

</details>

<details>

<summary>快速开始</summary>

1. 在 **`备份场景 > 自动备份场景`** 开启总开关（菜单项前出现 ✓）。
2. 在 **`备份场景`** 中选择间隔 10 / 20 / 30 分钟（默认 30 分钟）。
3. 在 **`备份上限`** 中选择 20 / 30 / 40 个或无限（默认无限）。
4. 之后按间隔自动保存并在 `Assets/_Temp/` 生成备份；可随时在 **`诊断信息`** 查看状态，或用 **`备份上限 > 识别并清理`** 手动核对清理。

</details>

<details>

<summary>自动备份流程</summary>

1. 总开关开启、非播放模式，且距上次备份达到设定间隔时触发一次备份。
2. 调用 `EditorSceneManager.SaveScene` 保存当前场景；未保存的新场景跳过并输出警告。
3. 保存成功后将场景复制到 `Assets/_Temp/<场景名>_yyyyMMdd_HHmmss.unity`，并刷新资源库。
4. 复制成功后执行备份上限清理；清理中的单个失败不影响已完成的保存与备份。

</details>

<details>

<summary>备份识别与上限清理规则</summary>

- **判定依据**：文件名末尾的 `<场景名>_yyyyMMdd_HHmmss` 时间戳；先剥离重名后缀（最多 4 层）再解析。
- **计数范围**：`Assets/_Temp/` 及其子目录下所有 `*.unity` 文件。
- **未识别文件**：不参与计数，也不会被自动删除，并在 Console 中以 `✗` 警告列出。
- **清理顺序**：上限有限且超限时，按解析出的备份时间从旧到新删除，直到回到上限以内。
- **保护新备份**：若系统时间回拨导致刚生成的备份时间戳最旧，会跳过该文件，避免写入后立即被删。
- **删除方式**：优先使用 `AssetDatabase.DeleteAsset`（连同 `.meta`），失败时直接删除文件与 `.meta` 并刷新。

</details>

<details>

<summary>识别并清理（手动）</summary>

菜单 **`备份上限 > 识别并清理`** 分三步执行：

1. **只读扫描**：把备份目录路径、`.unity` 总数、已识别备份数、未识别数，以及逐文件 `✓ 备份时间` / `✗ 未识别原因` 输出到 Console，不改动文件。
2. **未超限时**：上限为无限或备份数未超限，仅弹出结论信息框并结束。
3. **超限时确认**：弹窗写明将删除最旧的几个、保留最新的几个；点 **「删除 N 个」** 才执行清理并复查数量，点 **「取消」** 不做任何修改。

</details>

<details>

<summary>调整备份上限</summary>

选择 20 / 30 / 40 个或无限后：未超限时仅记录日志；已超限时弹窗显示当前数量与超出数量，可选择 **「立即清理」** 或 **「稍后」** 在下一次自动备份成功后清理。

</details>

<details>

<summary>诊断信息</summary>

打开 **`Tools > 自动备份工具 > 诊断信息`** 弹出模态窗口，内容示例：

```text
渲染管线：Built-in Render Pipeline (BRP)
自动备份开关：已开启
保存间隔：10 分钟
备份上限：20 个（还可再存 0 个）
上次备份：2026-10-30 16:41:54
备份目录：Assets/_Temp/（已存在）

说明：本工具只做场景保存与文件拷贝，与渲染管线无关，BRP / URP / HDRP 均可直接使用。
```

- 备份上限行会按状态显示 `无限（不自动删除）`、`N 个（还可再存 X 个）` 或 `N 个（已超出 X 个…）`；
- 存在无法识别时间戳的 `.unity` 文件时，会在状态后额外列出「未计入的文件」提示；
- 按 `Enter`、`Esc`、点击 OK 或关闭窗口均可关闭。

</details>

<details>

<summary>配置项（EditorPrefs）</summary>

配置保存在 Unity `EditorPrefs` 中，键统一以 `AutoSaveAndBackup.` 开头（按用户环境保存，不随工程同步）：

| 键名                                  | 类型       | 默认值     | 说明                                      |
| ----------------------------------- | -------- | ------- | --------------------------------------- |
| `AutoSaveAndBackup.Enable`          | `bool`   | `false` | 自动备份总开关                                 |
| `AutoSaveAndBackup.IntervalMinutes` | `int`    | `30`    | 备份间隔（分钟），仅 10 / 20 / 30，非法值回落为 30       |
| `AutoSaveAndBackup.MaxCount`        | `int`    | `0`     | 备份上限；`0` 为无限，有限档位 20 / 30 / 40，非法值回落为 0 |
| `AutoSaveAndBackup.LastBackupTime`  | `string` | 空       | 上次备份时间，用于跨编辑器会话继续计时                     |

</details>

<details>

<summary>Console 日志标签</summary>

| 标签                         | 含义                    |
| -------------------------- | --------------------- |
| `[AutoSaveAndBackup]`      | 保存、备份、清理、开关与配置变更的常规日志 |
| `[AutoSaveAndBackup · 识别]` | 「识别并清理」的只读扫描结果与清理结果   |

</details>

</details>

<details>

<summary>注意事项</summary>

- **备份目录固定**为 `Assets/_Temp/`，位于 `Assets` 下会生成 `.meta`；工具只处理 `*.unity` 文件，不触碰其他资源。
- **同秒内多次备份会互相覆盖**：文件名时间戳精度到秒，最短间隔为 10 分钟，正常使用不会遇到。
- **备份仍属工程内资源**：虽然脚本只在编辑器运行，发布构建前建议确认 `Assets/_Temp/` 不被场景或资源引用，或自行排除。
- **配置不随工程同步**：`EditorPrefs` 按用户环境保存，换机器或系统用户后需重新设置开关、间隔与上限。

</details>

<details>

<summary>发行信息</summary>

- **版本**：v2.9
- **发行包**：`release/v2.9/AutoSaveAndBackup_v2.9.zip`
- **包内文件**：`Assets/AutoSaveAndBackup.cs`、`README.md`、`使用介绍.html`
- **GitHub：**[github.com/clty04/AutoSaveAndBackup](https://github.com/clty04/AutoSaveAndBackup)
- **许可证**：[MIT](LICENSE)
- **贡献指南**：[CONTRIBUTING.md](CONTRIBUTING.md)
- **更新日志**：[CHANGELOG.md](CHANGELOG.md)

</details>
