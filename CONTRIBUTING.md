# 贡献指南

感谢愿意改进 AutoSaveAndBackup！无论是问题反馈、文档完善还是代码提交，都欢迎参与。

## 行为准则

请保持友善、尊重与建设性沟通，针对问题本身讨论，不进行人身攻击或无关争论。

## 报告问题

提交 Issue 时请尽量包含以下信息：

- Unity 版本与操作系统（例如 Unity 2022.3.62f3c1 / Windows 11）；
- 编辑器缩放比例（100% / 125% / 150% / 200%）；
- 复现步骤、期望结果与实际结果；
- Console 中相关的 `[AutoSaveAndBackup]` 日志或截图。

请勿在 Issue 中粘贴包含个人路径、账号或密钥等敏感信息的完整日志。

## 开发环境

- **Unity 版本**：2022.3 LTS（已验证 2022.3.62f3c1）。
- **依赖**：零第三方依赖，仅使用 Unity 内置编辑器 API 与 .NET 基础类库。
- **源码位置**：`Assets/AutoSaveAndBackup/Editor/AutoSaveAndBackup.cs`。
- **本地调试**：将本仓库作为 Unity 工程打开，或将脚本复制到测试工程的任意 `Editor` 目录下。脚本必须位于名为 `Editor` 的目录中（或仅限 Editor 平台的 asmdef），否则会因引用 `UnityEditor` 导致构建报错。

## 代码约定

- 保持单文件、零第三方依赖；新增逻辑须同时兼容 Built-in（BRP）、URP、HDRP。
- 所有面向用户的菜单、弹窗、提示与日志文案使用中文；不要直接暴露英文枚举名。
- 避免在代码、注释与文档中写入个人绝对路径、账号或其他敏感信息。
- 保持 `EditorPrefs` 键的 `AutoSaveAndBackup.` 前缀，涉及配置变更时优先提供向后兼容的迁移逻辑。
- 注释简洁清晰，说明意图与约束即可。

## 提交规范

提交信息建议使用 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/) 格式：

```text
feat: 新增功能
fix: 修复问题
docs: 文档变更
refactor: 重构（不改变外部行为）
chore: 构建、发行或杂项调整
```

示例：

```text
fix: 修复高 DPI 缩放下诊断窗口尺寸异常
docs: 补充 EditorPrefs 配置说明
```

请保持提交粒度清晰，一次提交只做一件事；涉及用户可见行为变化时同步更新 `CHANGELOG.md` 与 `README.md`。

## 提交 Pull Request

1. Fork 本仓库并从 `main` 创建分支，例如 `fix/dialog-dpi`。
2. 完成修改并按下方清单自测。
3. 提交 Pull Request，说明变更内容、关联 Issue 与验证方式。

### 自测清单

- [ ] Unity `-batchmode -quit -nographics` 编译通过，0 个 `error CS`。
- [ ] 在 100% 与 150% 缩放下验证菜单、自动备份与诊断窗口表现正常。
- [ ] 确认未引入第三方依赖或新的 `.meta`/临时文件。
- [ ] 已更新相关文档与 `CHANGELOG.md`。
- [ ] 提交内容中不包含个人路径、日志、缓存或敏感信息。

## 发行流程

1. 更新源码文件头与 `CHANGELOG.md`，确认版本号一致。
2. 准备发行包 `release/<版本>/AutoSaveAndBackup_<版本>.zip`，包内目录为：

   ```text
   Assets/AutoSaveAndBackup/Editor/AutoSaveAndBackup.cs
   docs/diagnostics-window.png
   README.md
   ```

3. 重新生成 `release/<版本>/SHA256SUMS.txt`：

   ```bash
   cd release/<版本>
   sha256sum AutoSaveAndBackup_<版本>.zip > SHA256SUMS.txt
   ```

4. 提交改动并打标签（例如 `v2.9`），在 GitHub Releases 中上传 zip 与校验文件。
