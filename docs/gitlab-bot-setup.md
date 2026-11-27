# GitLab 机器人账号配置手册（Autofix）

本文对应 v1.3/v1.4 架构中的 SCM 适配，目标是用最小权限创建一个专供 Autofix 使用的 GitLab 机器人，用于：

- 创建 / 更新 Merge Request
- 读取流水线状态
- 评论、打标签
- 在策略允许时合并 MR

机器人**不用于 clone 代码**（clone/fetch/push 由 Runner 的 Git 凭据完成），也**不持有发布凭据**。

---

## 0. 选择接入方式

| 方式 | 前提 | 推荐度 | 说明 |
|---|---|---|---|
| **ProjectTokens** | 每个项目 Maintainer | ★★★（无管理员） | 每个仓库一个项目访问令牌，不需要管理员 |
| **Group Access Token** | 组 Owner，GitLab 14.5+ | ★★☆（无管理员） | 不占用户席位，生命周期绑定组 |
| **Bot User + PAT** | GitLab 管理员 | ★★★（有管理员） | 通用，权限清晰，可加入多个组 |
| **Project Access Token（手工）** | 项目 Maintainer | ★☆☆ | 单仓库项目可用，多仓项目要建多个 |

多仓项目（后端/前端/H5/移动端）建议 **ProjectTokens** 或 **Group Access Token**，避免每个仓库手工建令牌。

> 当前环境没有 GitLab 管理员，默认走 **ProjectTokens**（第 4 节）或 **Group Access Token**（第 3 节）。

---

## 1. 方式 A：脚本创建 Bot User（需要管理员）

### 1.1 准备

- GitLab 地址：`https://gitlab.company.com`
- 管理员 Personal Access Token（scope：`api`，短期有效即可）
- 机器人邮箱：建议使用邮件组别名，例如 `autofix-bot@company.com`
- 组路径：例如 `ho` 或 `company/platform/ho`

### 1.2 执行

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 `
  -GitLabUrl https://gitlab.company.com `
  -AdminToken $env:GITLAB_ADMIN_TOKEN `
  -GroupPath ho `
  -Mode BotUser `
  -BotUsername autofix-bot `
  -BotName "Autofix Bot" `
  -BotEmail autofix-bot@company.com `
  -ExpiresInDays 90 `
  -WebhookUrl https://autofix.company.com/api/hooks/gitlab `
  -OutputTokenFile C:\secure\autofix-gitlab-bot.token `
  -OutputConfigPath .\autofix.gitlab.yaml
```

脚本会：

1. 校验管理员令牌；
2. 创建（或复用）Bot User；
3. 创建 scope=`api` 的 PAT；
4. 把 Bot 加入组，角色 Maintainer；
5. 检查每个项目的受保护分支是否允许 Maintainer 合并；
6. 配置 Webhook（如提供 URL）；
7. 输出 `autofix.yaml` 片段；
8. 把 Token 写入指定文件（ACL 仅当前用户），或只打印一次。

> 脚本不会把 Token 写进日志。`-OutputTokenFile` 是可选项；不提供时 Token 只在控制台显示一次。

### 1.3 自签证书 / 内网 GitLab

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 ... -SkipCertificateCheck
```

仅建议在受控内网使用；更稳妥的是把内部 CA 安装到 Runner 的信任链。

---

## 2. 方式 B：手工创建 Bot User（需要管理员）

没有管理员令牌时，跳过本节，直接看第 3/4 节。

### 2.1 创建账号

1. 使用管理员进入 **Admin Area → Users → New user**。
2. 填写：
   - Name：`Autofix Bot`
   - Username：`autofix-bot`
   - Email：`autofix-bot@company.com`（邮件组别名）
   - Access level：Regular
   - Can create groups：关闭
   - Projects limit：0
   - Password：随机强密码（保管在密码库）
   - 勾选 “Skip confirmation”
3. 创建后，用管理员 **Impersonate** 进入机器人账号。

> 不建议给机器人 2FA（部分 GitLab 版本不支持）；用 IP 限制、最小权限、短有效期令牌补偿。

### 2.2 加入组

1. 进入目标组 **Group → Members → Invite members**。
2. 搜索 `autofix-bot`，角色选 **Maintainer**。
3. 只加入需要自动化的组，不要给 Owner/Admin。

### 2.3 创建 PAT

在机器人账号下：**User Settings → Access Tokens → Add new token**

| 字段 | 值 |
|---|---|
| Name | `autofix-bot-20261128` |
| Expiration | 90 天后 |
| Scopes | **`api`** |

创建后立即复制 Token（只显示一次），存入服务器密钥库。

> 不需要 `write_repository`：推送由 Runner 完成。若采用 `git.identity.mode=bot` 且由机器人推送，才需要额外授权。

---

## 3. 方式 C：Group Access Token（无管理员，组 Owner）

1. 进入 **Group → Settings → Access Tokens**。
2. 创建 Token：
   - Name：`autofix-bot`
   - Role：**Maintainer**
   - Scopes：`api`
   - Expiration：90 天
3. 复制 Token。
4. 组内所有项目自动获得该机器人身份；受保护分支仍需允许 Maintainer 合并。

脚本模式：

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 `
  -GitLabUrl https://gitlab.company.com `
  -AdminToken $env:GITLAB_GROUP_OWNER_TOKEN `
  -GroupPath ho `
  -Mode GroupToken `
  -ExpiresInDays 90
```

> 如果 GitLab 版本不支持组访问令牌，用第 4 节 ProjectTokens。

---

## 4. 方式 D：ProjectTokens（无管理员，项目 Maintainer）

如果你不是 GitLab 管理员，但对每个项目有 **Maintainer** 权限，可以用项目访问令牌。脚本会遍历组内项目，为每个仓库创建一个 Maintainer 令牌，并输出 `tokens:` 映射。

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 `
  -GitLabUrl https://gitlab.company.com `
  -AdminToken $env:GITLAB_MAINTAINER_TOKEN `
  -GroupPath ho `
  -Mode ProjectTokens `
  -ExpiresInDays 90 `
  -WebhookUrl https://autofix.company.com/api/hooks/gitlab `
  -OutputTokenFile C:\secure\autofix-gitlab-tokens.json `
  -OutputConfigPath .\autofix.gitlab.yaml
```

输出：

```yaml
scm:
  default: gitlab
  providers:
    gitlab:
      baseUrl: https://gitlab.company.com
      api: v4
      group: ho
      mode: project-tokens
      tokens:
        ho/backend: secret:gitlab-ho-backend
        ho/frontend: secret:gitlab-ho-frontend
        ho/h5: secret:gitlab-ho-h5
      webhookSecretRef: secret:gitlab-hook-secret
```

- `-OutputTokenFile` 在多个令牌时写入 JSON：`{ "ho/backend": "glpat-...", ... }`，文件 ACL 仅当前用户。
- 服务端按仓库路径选择令牌；新增仓库时重新运行脚本或手工创建。
- 每个项目令牌的机器人身份不同（GitLab 自动创建的 project bot），审计时按项目区分。
- 轮换：在项目 **Settings → Access Tokens** 撤销旧令牌，重新运行脚本。

> 如果连 Maintainer 都没有，只能请组 Owner/管理员创建 **Group Access Token** 或 Bot User。

---

## 5. 校验已有 Token

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 `
  -GitLabUrl https://gitlab.company.com `
  -BotToken $env:GITLAB_BOT_TOKEN `
  -GroupPath ho
```

输出会检查：

- Token 是否有效、属于哪个用户；
- 组访问级别是否 ≥ 40（Maintainer）；
- 每仓受保护分支的 `allow_to_merge` 是否包含 40；
- Webhook 是否存在（如提供 URL）。

---

## 6. 受保护分支与合并权限

Autofix 的自动合并依赖 GitLab 的合并能力，必须确认：

| 设置 | 建议 |
|---|---|
| Protected branch | `main` / `master` / `release/*` |
| Allowed to merge | **Maintainers**（机器人是 Maintainer） |
| Allowed to push | **No one**（功能分支由 Runner 推送，不直推主干） |
| Pipelines must succeed | 开启 |
| Approval rules | 按项目；自动合并场景建议 0 或由独立审查 Agent 提供证据 |
| Merge method | 按团队习惯；建议 Merge commit 或 Squash |
| Merge checks | 开启 “All threads must be resolved” 等 |
| Merge trains | 多任务并行时建议开启（GitLab Premium 可能要求） |

> 如果 `allow_to_merge` 只允许 Developer（30）或 Maintainer（40）之外的角色，脚本会给出 WARN；自动合并会失败。

---

## 7. Webhook

在 **Project → Settings → Webhooks** 添加（或由脚本批量添加）：

| 字段 | 值 |
|---|---|
| URL | `https://autofix.company.com/api/hooks/gitlab` |
| Secret token | 随机 32 字节（hex），保存为 `secret:gitlab-hook-secret` |
| Trigger | Push events、Merge request events、Pipeline events、Comments |
| SSL verification | 内网自签可关闭，但建议安装内部 CA |

服务端校验 `X-Gitlab-Token`，并用 `X-Gitlab-Event-UUID` 做幂等。

---

## 8. 生成 `autofix.yaml` 片段

脚本会输出类似：

```yaml
scm:
  default: gitlab
  providers:
    gitlab:
      baseUrl: https://gitlab.company.com
      api: v4
      botUser: autofix-bot
      group: ho
      tokenRef: secret:gitlab-bot
      webhookSecretRef: secret:gitlab-hook-secret
```

ProjectTokens 模式则输出 `mode: project-tokens` + `tokens:` 映射。

Token 与 Webhook Secret 不要写进 YAML；`tokenRef`/`tokens` 指向服务端密钥库（Data Protection/KMS 加密）。

---

## 9. 验证清单

- [ ] `GET /api/v4/user` 返回机器人账号
- [ ] `GET /api/v4/groups/{group}` 可访问
- [ ] 机器人组/项目角色 = Maintainer
- [ ] 受保护分支 `allow_to_merge` 包含 40
- [ ] 能在一个测试项目创建 MR
- [ ] 能在测试 MR 上评论
- [ ] Webhook 能收到 `merge_request` 与 `pipeline` 事件
- [ ] Token 过期时间已登记，90 天内轮换
- [ ] Token 未出现在 Git、日志、聊天记录

---

## 10. 排错

| 现象 | 原因 | 处理 |
|---|---|---|
| 401 Unauthorized | Token 错误/过期/被吊销 | 重新创建；检查是否复制完整 |
| 403 Forbidden | 不是 Maintainer；受保护分支不允许合并；审批未满足 | 检查组/项目角色、`allow_to_merge`、审批规则 |
| 404 Not Found | 组路径错误；Token 无该组权限 | 用完整 `full_path`；确认成员关系 |
| 422 Unprocessable | 用户名/邮箱已存在；Token 名称重复；有效期超限 | 换用户名/邮箱；检查 GitLab 最大有效期 |
| Webhook 401/403 | Secret 不匹配；URL 不可达 | 对齐 `X-Gitlab-Token`；检查反代与 TLS |
| 自签证书错误 | 内部 CA 未信任 | 安装 CA，或临时 `-SkipCertificateCheck` |
| 合并失败 “not approved” | 审批规则要求人工 | 调整审批规则，或走人工合并 |
| 合并失败 “pipeline must succeed” | 流水线未通过 | 修复流水线；检查 required jobs |
| ProjectTokens 403 | 不是项目 Maintainer | 让项目 Maintainer 执行，或改用 Group Access Token |

---

## 11. 安全建议

1. **专用身份**：Bot User 不要用个人账号；Project Token 只授予必需项目。
2. **最小 scope**：只给 `api`；不用的 scope 一律不给。
3. **最小权限**：Maintainer 足够；不要 Owner/Admin。
4. **短有效期**：90 天轮换；到期前 14 天提醒。
5. **密钥隔离**：Token 只存服务端加密库；Runner 不持有 SCM Bot Token。
6. **网络限制**：GitLab 只允许 Autofix 服务器/Runner 网段访问；公网暴露时加 IP allowlist。
7. **审计**：机器人操作可在 GitLab Audit Events 中追踪；Autofix 侧也记录 MR/合并操作。
8. **触发限制**：`/autofix` 命令与 `autofix` 标签只允许指定角色/成员使用。
9. **禁止自审**：机器人不能给自己的 MR 审批；自动合并需要独立审查 Agent 或人工审批。
10. **轮换演练**：至少演练一次 Token 轮换，确保不停机。

---

## 12. 后续：`autofix gitlab doctor`

M0 会在 CLI 中提供：

```powershell
autofix gitlab doctor --project HO
```

它会复用本脚本的检查逻辑，但通过服务端配置与密钥库执行，不需要每次手工传 Token。
