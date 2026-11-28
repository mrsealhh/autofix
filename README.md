# Autofix

面向团队的需求/Bug 自动化处理平台：项目制、多仓库、多 Agent、自动合并、测试环境发布与负责人通知。

> 当前状态：**M0 + M1 切片已落地并可运行**（.NET 10 + SQLite/PostgreSQL + 个人 Runner 接单与远程执行 + 多仓 TaskRepo + Agent 适配 + 验证/合并/发布闭环 + Web 看板 + 测试）。
> 架构决策见 `C:\Users\Administrator\Desktop\AICoding\autofix\` 下的 v1.0–v1.3 文档。

---

## 已实现（M0）

- **项目/仓库/模块注册**：从 `autofix.yaml` 读取，启动时同步到数据库。
- **需求收件箱 API**：`POST /api/requirements`，自动路由到项目/模块（显式 > 关键词 > 单项目兜底）。
- **多仓任务**：一个 Task 生成多个 `TaskRepo`（后端/前端/H5/移动端），每仓独立分支。
- **个人 Runner 接单**：`JobOffer` 状态机（offered/accepted/declined/expired），默认不强制派发。
- **远程 Runner 执行**：Runner 通过 claim/complete 协议领取 Run，在本机 worktree 执行 Agent/验证/commit/push，服务端创建 MR。
- **Agent 适配器**：opencode / Claude Code / Codex 的命令构建与 JSONL 解析；Fake Agent 用于演示。
- **隔离执行**：git worktree + bootstrap + `.autofix` 结果契约。
- **平台验证**：构建/测试/lint/security 命令，日志落盘，失败回灌任务。
- **失败重试**：按 `agents.maxAttempts` 自动重新排队并生成新 Offer，超过阈值转人工。
- **队列自愈**：拒绝/过期的 Offer 与退避到期任务由 `QueueScheduler` 自动重新 Offer（优先上次 Runner，其次在线 Runner）。
- **可观测性**：`/metrics`（任务/Offer/Run/Runner/发布/SSE）与带 DB 检查的 `/healthz`。
- **Diff 审阅**：ChangeSet 存 patch，看板可查看增/删/块高亮的统一 Diff（超 512KB 截断）。
- **提交**：平台执行 commit（带 `Task-Id/Run-Id/Agent` trailer）；无远端时保留本地提交。
- **SCM Provider**：GitLab MR / GitHub PR / Gitee PR，统一创建评审、评论、合并、检查状态。
- **GitLab MR**：token 缺失时跳过并保留本地提交。
- **自动合并策略**：风险评分 + 受保护路径/迁移/依赖硬阻断；按仓库 Merge Queue 串行合并，合并前检查 SCM checks。
- **Assisted Publish**：Ed25519 签名发布单 + Skill 哈希校验 + 部署机执行 + 健康检查 + 结果回传。
- **SCM Webhook**：GitLab / GitHub / Gitee 合并事件回写任务状态（Token/HMAC 校验）。
- **NeedsInput 闭环**：Agent 提问 → 任务挂起 → 人工回答 → 重新生成 Offer，复用 worktree 并尝试 resume 原会话。
- **MCP Server**：9 个 stdio 工具，外部 Agent/IDE 可查询任务、接单、回答、看发布单。
- **通知**：Outbox + 站内通知 + 可选 Webhook（企微/钉钉/飞书/Slack 中转）。
- **Web 看板**：任务/Offer/Runner/发布单/通知，支持一键 Demo、接单/拒绝/回答。
- **实时事件**：`/api/events` SSE + DbContext 变更广播，看板实时刷新（轮询兜底）。
- **审计/事件**：Task 状态迁移、Commit、Offer、Run 事件全记录。
- **跨平台**：`win-x64` / `linux-x64`；Windows Service/systemd 预留；SQLite 本地、PostgreSQL 团队环境。
- **测试**：48 个单元/集成测试（状态机/路由/Agent 解析/配置/SCM 契约/清理/NeedsInput/重试/队列调度/合并队列/合并前置复验/Webhook 等）。

---

## 快速开始（本地，Fake Agent）

```powershell
cd F:\gitlab\autofix\autofix

dotnet build
dotnet test

# 终端 1：启动控制平面（默认 http://localhost:5080）
dotnet run --project src/Autofix.Server

# 终端 2：跑一条端到端 Demo
dotnet run --project src/Autofix.Cli -- demo
```

打开 <http://localhost:5080> 可以看到任务、Offer、Runner、通知和事件时间线。

Demo 会自动：

1. 创建 `test-repo`（git 仓库）与 `demo-runner`；
2. 创建需求 → 路由到 `DEMO` 项目；
3. 生成 `JobOffer` → 接单 → 创建 Run；
4. Fake Agent 在 worktree 写入 `demo-greeting.txt`；
5. 平台验证（默认无命令）→ commit；
6. 任务进入 `Review`，看板展示提交与事件。

> 端口被占用时：`$env:ASPNETCORE_URLS='http://localhost:5180'`，CLI 加 `--server http://localhost:5180`。

---

## 使用真实 Agent

修改 `autofix.yaml`（可复制 `samples/autofix.multirepo.yaml`）：

```yaml
agents:
  useFake: false
  defaultAgent: opencode   # opencode | claude | codex
  defaultModel: magpie/opencode-go/deepseek-v4.1-flash
  timeoutMinutes: 45
  maxAttempts: 2           # 失败自动重试上限
  retryBaseDelaySeconds: 30
  retryMaxDelaySeconds: 1800
```

要求：

- `opencode` / `claude` / `codex` 已在本机登录并加入 `PATH`；
- 仓库存在且是 git 仓库；
- 项目配置里提供 `path`、`defaultBranch`、`verify` 命令；
- 个人 Runner 使用登录用户身份运行（不要用 LocalSystem），否则读不到 Agent 登录态。

Agent 最终必须写 `.autofix/result.json`（Schema 在运行时生成），平台仍以构建/测试结果为准。

---

## 数据库迁移

```powershell
dotnet tool restore
$env:AUTOFIX_DESIGN_PROVIDER = 'postgres'
dotnet ef migrations add <Name> `
  --project src/Autofix.Infrastructure `
  --startup-project src/Autofix.Server `
  --context AutofixDbContext `
  --output-dir Migrations/Postgres
```

服务端在 PostgreSQL 下启动时自动 `MigrateAsync()`；SQLite 使用 `EnsureCreated()`。

## 常用 CLI

```powershell
dotnet run --project src/Autofix.Cli -- demo
dotnet run --project src/Autofix.Cli -- task list
dotnet run --project src/Autofix.Cli -- task show <taskId>
dotnet run --project src/Autofix.Cli -- task create --title "修复订单超时" --body "..." --project HO
dotnet run --project src/Autofix.Cli -- offer list
dotnet run --project src/Autofix.Cli -- offer accept <offerId>
dotnet run --project src/Autofix.Cli -- runner register --name alice-win --workspace D:\autofix-worktrees --owner alice
dotnet run --project src/Autofix.Cli -- gitlab doctor
dotnet run --project src/Autofix.Cli -- workspace cleanup --root D:\autofix-worktrees --days 7 --dry-run
```

个人 Runner 常驻：

```powershell
dotnet run --project src/Autofix.Runner -- --server http://localhost:5080 --name alice-win --workspace D:\autofix-worktrees --auto-accept --retention-days 7
```

> `server.executionMode` 支持 `local` 与 `remote`：
> - `local`：服务端进程直接执行（适合单机演示/共享构建机）。
> - `remote`：Runner 领取 Job，在成员本机执行（适合“每人自己的 Agent 账号”）。
>
> 远程模式示例：`dotnet run --project src/Autofix.Server -- --config samples/autofix.remote-demo.yaml`，再启动上面的 Runner。
> 远程 Runner 只在有 `scmProject` + GitLab Token 时才创建 MR；否则任务停在 Review，等待人工处理。

## Assisted Publish（发布单）

默认策略是“自动合并 + 合并后自动生成发布单”，但**发布动作由部署机执行**，不需要常驻发布 Runner：

```powershell
# 查看待执行发布单
dotnet run --project src/Autofix.Cli -- publish list

# 为某个任务生成发布单（自动流程通常已生成）
dotnet run --project src/Autofix.Cli -- publish prepare <taskId> --skill publish-noop --env test --platform windows --output order.json

# 在部署机执行（校验 Ed25519 签名 + Skill 哈希 + 有效期 + 本机防重）
dotnet run --project src/Autofix.Cli -- publish execute --order order.json

# 离线执行（不联网回传，生成 result 文件）
dotnet run --project src/Autofix.Cli -- publish execute --order order.json --offline

# 回滚（执行 Skill 的 rollback 步骤）
dotnet run --project src/Autofix.Cli -- publish rollback --order order.json --offline
```

- 发布单包含 `ReleaseManifest`（各仓 commit/分支/PR）。
- 服务端用 Ed25519 私钥签名；CLI 用发布单内的公钥验证。
- CLI 校验 `skill.hash`，防止部署机上的 Skill 被篡改。
- 执行后本机写 `.executed` 标记，重复执行需 `--force`。
- 服务端在 `POST /api/publish-orders/{id}/result` 后独立做健康检查，通过才标记 Verified。
- 同一项目/环境同时只允许一个待执行发布单（环境锁）。
- `publish.approval.default` 不是 `none` 时，需先 `autofix publish approve <orderId>` 才能执行。
- `delivery.publish.batchWindow` 大于 0 时，合并后任务先进入 `ScheduledRelease` 队列，窗口到期再生成一个批量发布单。
- 示例 Skill：`skills/publish-demo`（Windows）、`skills/publish-demo-linux`（Linux）、`skills/publish-noop`（测试）。

自动策略在 `autofix.yaml`：

```yaml
delivery:
  merge:
    mode: auto_with_restrictions   # auto | auto_with_restrictions | human | disabled
    protectedPaths: ["**/appsettings*.json", "**/Migrations/**"]
    mergeQueue: per_repo
    precheck: true                 # fetch/rebase/verify 通过后再 force-push 与合并
  publish:
    mode: auto_after_merge
publish:
  mode: assisted                   # runner | assisted | manual
  defaultSkill: publish-noop
```

> 演示默认使用 `echo verify-ok` 作为验证命令；真实项目请在 `repos[].verify` 中换成构建/测试命令。

---

## 配置示例

- `samples/autofix.demo.yaml`：最小可跑（Fake Agent、SQLite、本地执行）。
- `samples/autofix.multirepo.yaml`：HO 后端/前端/H5/移动端，含 GitLab ProjectTokens、验证与策略。
- `deploy/autofix.postgres.yaml` + `deploy/docker-compose.yml`：团队共享 PostgreSQL 部署（Docker 未在本机验证）。

服务端配置文件查找顺序：`--config` → `AUTOFIX_CONFIG` → 当前目录 `autofix.yaml` → 内置 DEMO 配置。

常用环境变量：

| 变量 | 用途 |
|---|---|
| `AUTOFIX_CONFIG` | 配置文件路径 |
| `AUTOFIX_API_TOKEN` | CLI/Runner 调用 API 的令牌 |
| `server.users[].tokenRef` | 团队成员 Token（`secret:user-xxx` → `AUTOFIX_SECRET_USER_XXX`） |
| `server.users[].role` | Admin / Maintainer / Developer / Viewer |
| `AUTOFIX_SECRETS` | JSON 字典形式的密钥（本地开发） |
| `AUTOFIX_SECRET_*` | 单个密钥，如 `AUTOFIX_SECRET_GITLAB_BOT` |
| `ASPNETCORE_URLS` | 监听地址 |

---

## API 摘要

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/healthz` | 健康检查（含 DB 连接） |
| GET | `/metrics` | Prometheus 文本指标 |
| GET | `/api/projects` | 项目/仓库/模块 |
| POST | `/api/requirements` | 创建需求并生成 Task |
| GET | `/api/tasks?limit=&offset=` / `/api/tasks/{id}` | 任务列表/详情（含 Run/事件/验证；详情有上限） |
| GET | `/api/tasks/{id}/diff/{repoId}` | 查看该仓变更 patch |
| POST | `/api/tasks/{id}/offer` | 向 Runner 发 Offer |
| GET | `/api/offers` | Offer 列表 |
| POST | `/api/offers/{id}/accept` | 接单并创建 Run |
| POST | `/api/offers/{id}/decline` | 拒绝 |
| POST | `/api/runners/register` | 注册个人/共享 Runner |
| POST | `/api/runners/{id}/heartbeat` | 心跳 |
| GET | `/api/runners` | Runner 列表 |
| POST | `/api/runs/{id}/events` | 上报 Agent 事件 |
| POST | `/api/runs/{id}/result` | 上报执行结果 |
| GET | `/api/notifications` | 通知 |
| POST | `/api/demo/run` | 一键 Demo |
| POST | `/api/hooks/gitlab` | GitLab Webhook 占位（M1 完整处理） |

---

## 目录

```
src/
  Autofix.Domain/          实体、状态机、生命周期
  Autofix.Application/     用例、接口、路由、任务/Offer/执行服务
  Autofix.Infrastructure/  EF Core、SQLite/PostgreSQL、Git、Worktree、GitLab、通知
  Autofix.Agents/          opencode / Claude / Codex / Fake 适配器
  Autofix.Server/          ASP.NET Core API + Hosted Services + Web 看板
  Autofix.Runner/          个人 Runner 注册/心跳/接单进程
  Autofix.Cli/             autofix CLI
  Autofix.Mcp/             MCP 占位（M1+）
tests/
  Autofix.Tests/           状态机/路由/Agent 解析/配置/Seed
web 看板：src/Autofix.Server/wwwroot/index.html
```

---

## GitLab 机器人

无管理员时走 **ProjectTokens**（每个仓库一个项目访问令牌）或 Group Access Token：

```powershell
.\scripts\gitlab-bot-bootstrap.ps1 `
  -GitLabUrl https://gitlab.company.com `
  -AdminToken $env:GITLAB_MAINTAINER_TOKEN `
  -GroupPath ho `
  -Mode ProjectTokens `
  -ExpiresInDays 90 `
  -WebhookUrl https://autofix.company.com/api/hooks/gitlab `
  -OutputConfigPath .\autofix.gitlab.yaml
```

详见 [docs/gitlab-bot-setup.md](docs/gitlab-bot-setup.md)、[docs/scm-providers.md](docs/scm-providers.md)；实施状态与验证记录见 [docs/IMPLEMENTATION-STATUS.md](docs/IMPLEMENTATION-STATUS.md)；性能/交互评审见 [docs/PERFORMANCE-UX-REVIEW.md](docs/PERFORMANCE-UX-REVIEW.md)。

## 团队鉴权（最小 RBAC）

`server.users` 配置多个成员 Token 后，`/api` 请求必须携带 `X-Autofix-Token`：

```yaml
server:
  users:
    - name: zhangsan
      role: Maintainer
      tokenRef: secret:user-zhangsan
    - name: wangwu
      role: Developer
      tokenRef: secret:user-wangwu
```

角色门禁：合并/发布准备需要 Maintainer+；创建需求/接单/回答需要 Developer+；Viewer 只读。
未配置 `users` 时退化为单 `apiToken` 或本地匿名模式。
OIDC/OAuth2 见 [docs/auth-rbac.md](docs/auth-rbac.md)。

## MCP Server

`src/Autofix.Mcp` 提供 stdio MCP 服务端（9 个工具：任务查询/创建、Offer 接单、NeedsInput 回答、发布单、Runner、合并策略）。

```powershell
dotnet run --project src/Autofix.Mcp
```

客户端配置见 [src/Autofix.Mcp/README.md](src/Autofix.Mcp/README.md) 或 `samples/mcp.config.json`。已用 MCP C# 客户端验证工具发现。

---

## 已知边界

- 远程 Runner 已支持 claim/complete；真实 GitLab 的 MR/合并链路仍需实例联调。
- PostgreSQL 使用正式 EF Migrations（`src/Autofix.Infrastructure/Migrations/Postgres`）；SQLite 本地仍用 `EnsureCreated`。
- Web 看板是单页轮询版；M1 接 SignalR 实时流。
- MCP Server 暂为占位。
- Docker/PostgreSQL Compose 未在本机实际启动验证（本机无 Docker）。
- Webhook 只记录，不做 GitLab 事件驱动状态同步（M1）。

## 许可

MIT
