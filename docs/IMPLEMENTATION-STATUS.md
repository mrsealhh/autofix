# Autofix 实施状态（M0 + M1 切片）

- 日期：2026-11-28
- 代码位置：`F:\gitlab\autofix\autofix`
- 架构依据：Desktop `AICoding\autofix` 下 v1.0–v1.3 文档
- 当前提交：`c7716d7`
- 性能/交互评审：[PERFORMANCE-UX-REVIEW.md](PERFORMANCE-UX-REVIEW.md)

## 1. 已完成能力

| 能力 | 状态 | 说明 |
|---|---|---|
| 项目/仓库/模块注册 | 完成 | `autofix.yaml` → SQLite/PostgreSQL；启动时同步 |
| 需求收件箱 | 完成 | `POST /api/requirements`；显式/关键词/单项目兜底路由 |
| 多仓任务 | 完成 | `TaskRepo[]`，每仓独立分支与 worktree |
| 个人 Runner 接单 | 完成 | `JobOffer` offered/accepted/declined/expired；默认不强制派发 |
| 远程 Runner 执行 | 完成（基础） | `POST /api/runners/{id}/jobs/claim` + `POST /api/runs/{id}/complete`；本机 worktree/Agent/验证/commit/push |
| Runner 平台识别 | 完成 | 注册时上报 `platform`（windows/linux），Job 按平台下发验证命令 |
| Agent 适配 | 完成 | opencode / Claude Code / Codex 命令构建与 JSONL 解析；Fake Agent |
| 隔离执行 | 完成 | git worktree + bootstrap + `.autofix` 结果契约 |
| 平台验证 | 完成 | build/test/lint/security；日志落盘；失败回灌 |
| 提交 | 完成 | 平台 commit + trailers；无远端保留本地提交 |
| Merge Request | 完成 | GitLab / GitHub / Gitee Provider；token 缺失时跳过并保留本地提交 |
| 自动合并策略 | 完成 | 风险评分、受保护路径/迁移/依赖阻断、人工兜底 |
| Merge Queue | 完成 | 按 RepoId 串行；PostgreSQL advisory lock / SQLite 本地锁；合并前检查 SCM checks；失败阻断/PartiallyMerged |
| Merge 前置复验 | 完成 | `precheck` 开启后先在本地或 Runner 执行 fetch/rebase/verify，通过后才 force-push 与合并；回传 rebase 后新 HEAD，ChangeSet 同步更新 |
| SCM 契约测试 | 完成（待实例联调） | Stub HTTP 校验 GitLab/GitHub/Gitee 的 URL、Token、请求体与 checks 解析；修正 GHE 主机判定 |
| 事件历史 | 完成 | `/api/tasks/{id}/events?runId&limit&offset` + 前端 Full event log 分页弹窗 |
| 通知聚合 | 完成 | 同任务同事件在 Outbox 分发时合并为一条聚合通知 |
| Assisted Publish | 完成 | Ed25519 签名发布单 + Skill 哈希 + 部署机执行 + 健康检查 |
| 发布批量窗口 | 完成 | `ScheduledRelease` 队列；按 `batchWindow` 聚合任务后生成一个发布单 |
| 发布安全 | 完成 | 环境锁（同环境单发布单）+ 人工审批拦截（`publish approve`）+ Skill rollback 步骤 |
| RBAC / OIDC | 完成（OIDC 待实例验证） | 多用户 Token + 角色门禁；项目成员表种子；JWT Bearer 配置 |
| Runner 自动清理 | 完成 | Runner 每小时按 `--retention-days` 清理旧 worktree |
| 发布回滚 | 完成 | 签名发布单含 rollback 步骤；CLI `publish rollback` 执行并回传 |
| 发布单防重 | 完成 | 部署机 `.executed` 标记，需 `--force` 才能重跑 |
| SCM Webhook | 完成（待实例验证） | GitLab Token / GitHub HMAC / Gitee Token；合并事件回写任务状态 |
| NeedsInput 闭环 | 完成 | Agent 提问 → 任务 NeedsInput → 人工回答 → 重新 Offer → 继续执行 |
| 会话续接 | 完成（基础） | Run 记录 SessionId；回答后新 Run 复用同 worktree，并按 `Resume` 使用 Claude `--resume` / Codex `exec resume` / OpenCode `--session` |
| MCP Server | 完成 | 9 个 stdio 工具；已用 MCP C# 客户端验证发现 |
| 通知 | 完成 | Outbox + 站内 + 可选 Webhook |
| Web 看板 | 完成 | 任务/Offer/Runner/发布单/通知；一键 Demo、接单/拒绝/回答 |
| 实时事件 | 完成 | `/api/events` SSE + DbContext 变更广播；看板实时刷新，轮询兜底 |
| Worktree 清理 | 完成 | `autofix workspace cleanup --root ... --days N`，默认 dry-run；按 `.git` 元数据解析仓库并 `git worktree remove` |
| 审计 | 完成 | Task 迁移、Offer、Commit、Merge、Publish 全记录 |
| 跨平台 | 完成（编译） | `win-x64` / `linux-x64`；Windows Service/systemd 预留 |
| 失败重试 | 完成 | 按 `agents.maxAttempts` 重新排队；`NextAttemptAt` 指数退避，调度器到期生成新 Offer |
| 队列调度 | 完成 | `QueueScheduler` 统一处理 Queued 任务：拒绝/过期立即重发，退避到期再发；优先亲和 Runner，无在线 Runner 时保持排队 |
| 可观测性 | 完成 | `/metrics` 输出任务/Offer/Run/Runner/发布/批量/SSE 指标；`/healthz` 带 DB 检查 |
| Diff 审阅 | 完成 | ChangeSet 存 patch（512KB 上限）+ `/api/tasks/{id}/diff/{repoId}` + 前端高亮弹窗 |
| 任务分页 | 完成 | API `limit/offset`；前端 Load more（最大 1000） |
| 测试 | 完成 | 48 个单元/集成测试全部通过；统一脚本 `scripts/verify-all.ps1` 全绿 |

## 2. 统一验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verify-all.ps1 -BasePort 5250
```

当前结果：

```
[PASS] Release build
[PASS] Unit and integration tests
[PASS] Local end-to-end + publish + rollback
[PASS] Remote runner claim/complete
[PASS] RBAC token and role gates
[PASS] SSE event stream
[PASS] Working tree is clean
ALL VERIFICATIONS PASSED
```

## 3. 已验证的端到端链路

在 Windows 本机（端口 5192）实际跑通：

```
需求 → 路由(DEMO) → Task + TaskRepo
  → JobOffer(demo-runner) → 接单 → Run
  → worktree(demo-repo) → Fake Agent 写入 demo-greeting.txt
  → 平台验证 `echo verify-ok` (Passed)
  → commit (Task-Id/Run-Id/Agent trailers)
  → 合并策略 score=0, allowed=true
  → 自动合并 (本地无 PR → TaskRepo=Merged, Task=Merged)
  → 自动生成发布单 (publish-noop, Ed25519 签名)
  → CLI publish execute → 签名/哈希/有效期校验
  → POST result → 健康检查(无后置条件) → Release Verified
```

远程 Runner 链路也已验证（端口 5193）：

```
server: --config samples/autofix.remote-demo.yaml  (executionMode=remote)
runner: --name remote-runner --workspace %TEMP%\autofix-remote-worktrees --auto-accept
结果: Run Succeeded, 本机 commit, 验证 Passed, task=Review（无 GitLab 时等待人工 MR）
```

验证命令：

```powershell
dotnet build -c Release
dotnet test -c Release

dotnet run --project src/Autofix.Server
dotnet run --project src/Autofix.Cli -- demo

# 远程模式
dotnet run --project src/Autofix.Server -- --config samples/autofix.remote-demo.yaml
dotnet run --project src/Autofix.Runner -- --server http://localhost:5193 --name remote-runner --workspace %TEMP%\autofix-remote-worktrees --auto-accept

dotnet run --project src/Autofix.Cli -- publish list
dotnet run --project src/Autofix.Cli -- publish prepare <taskId> --skill publish-noop --output order.json
dotnet run --project src/Autofix.Cli -- publish execute --order order.json
```

## 4. 关键实现位置

| 主题 | 文件 |
|---|---|
| 领域实体/状态机 | `src/Autofix.Domain/Entities.cs`、`Lifecycles.cs` |
| 路由 | `src/Autofix.Application/RoutingService.cs` |
| 任务/接单 | `TaskService.cs`、`OfferService.cs` |
| 队列调度/重试 | `QueueScheduler.cs`、`TaskRetryService.cs` |
| 执行 | `TaskExecutionService.cs` |
| 合并策略/合并 | `ReleaseService.cs`（`MergePolicyService`）、`MergeService.cs` |
| 发布单/签名 | `ReleaseService.cs`、`Infrastructure/PublishInfrastructure.cs` |
| Agent 适配 | `src/Autofix.Agents/*` |
| Git/Worktree/SCM | `Infrastructure/GitService.cs`、`WorkspaceService.cs`、`GitLabScmProvider.cs` |
| API/看板 | `src/Autofix.Server/ApiEndpoints.cs`、`wwwroot/index.html` |
| GitLab 机器人 | `scripts/gitlab-bot-bootstrap.ps1`、`docs/gitlab-bot-setup.md` |
| 发布 Skill 样例 | `skills/publish-demo`、`publish-demo-linux`、`publish-noop` |

## 5. 尚未完成（下一阶段）

1. **真实 SCM 联调**：GitLab/GitHub/Gitee Provider 已实现，但本机无实例，未验证真实 MR/PR/合并/Webhook。
2. **SQLite Migrations**：PostgreSQL 已有正式 Migrations；SQLite 仍用 `EnsureCreated`（本地开发足够，生产统一用 PG）。
3. **真实 PostgreSQL/Compose 联调**：本机无 Docker/psql；Provider 与 Compose 已写好但未实测。
4. **多实例实时推送**：SSE 已实现；多实例部署需要 Redis backplane 或共享事件总线。
5. **真实 Agent 会话续接**：已按 Adapter 传 `Resume`（Claude/Codex/OpenCode），但本机未跑真实 Agent 账号验证；Fake 链路已验证 SessionId 跨 Run 复用。
6. **发布列车**：批量窗口、环境锁、审批、回滚已实现；跨项目发布列车与自动回滚触发仍待实现。
7. **RBAC/SSO**：Token 角色门禁、项目成员表、OIDC/JWT 配置已接入；OIDC 需要真实 IdP 验证，项目级成员权限尚未在接口层强制。
8. **Worktree 配额**：CLI + Runner 定时清理已接入；磁盘配额/最大保留数策略待接。
9. **移动端发布**：仅预留平台/审批字段，未接 APK/TestFlight。
10. **多实例队列派发**：`QueueScheduler` 适合单实例控制平面；多实例建议为 `JobOffers(TaskId) WHERE Status=Offered` 加 PG 部分唯一索引或分布式锁，避免重复 Offer。

## 6. 已知注意事项

- `dotnet run --project` 的工作目录是项目目录，配置中的相对路径会按配置文件所在目录解析；默认配置使用仓库根的绝对路径。
- 个人 Runner 应以登录用户身份运行，否则读不到 Claude/Codex/opencode 登录态。
- 发布签名私钥在 `data/release-ed25519.key`，丢失后旧发布单无法验证；需备份并限制 ACL。
- GitLab 无管理员时使用 `-Mode ProjectTokens`（每个仓库一个项目访问令牌）。
- Docker/Compose 需要把仓库目录挂载到容器内的 `path` 配置位置。
