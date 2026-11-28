# Autofix 性能 / 自动化流程 / 前端交互评审

- 日期：2026-11-28
- 范围：控制平面、Runner、Task 执行、发布流程、Web 看板
- 结论：核心链路已可用；本轮优先修复了“事件写放大、详情无界增长、SSE 背压、Runner 卡死、前端输入丢失”等高收益问题，并补充了统一验证。

---

## 1. 性能评估与优化

### 1.1 已发现并修复

| 问题 | 影响 | 处理 |
|---|---|---|
| Agent 每个事件都 `SaveChanges` | 一次 Run 可能产生数百次 DB 写 + SSE 广播，SQLite/PG 压力大 | `TaskExecutionService` 按 **25 条或 250ms** 批量落库 |
| Runner 每个事件一次 HTTP | 远程执行网络往返多，服务端请求数高 | 新增 `POST /api/runs/{id}/events/batch`，Runner 同样批量上报 |
| Task 详情加载全部 Run/Event | 长任务详情响应过大、GC 抖动 | 详情只取 **最近 20 个 Run / 500 条 Event**，其余保留在库中 |
| 多集合 `Include` 笛卡尔积 | 任务列表/详情查询放大 | 列表 `AsSplitQuery()`；详情改为按 Run/Event/Verification 分查询 |
| 缺少高频查询索引 | `Run/Event/Verification/PR/Offer` 查询随数据增长变慢 | 增加 `Run(TaskId,StartedAt)`、`AgentEvent(RunId,Seq)` 唯一索引、`Verification.RunId`、`PullRequest(Provider,Number)` 等，并生成 PG Migration |
| SSE 订阅无界 | 慢客户端可导致内存增长 | 改为 **容量 256、DropOldest** 的有界 Channel |
| 无响应压缩 | 大 JSON 详情传输慢 | 启用 ResponseCompression（JSON/CSS/JS/HTML，SSE 不压缩） |
| Runner 卡死/离线任务悬挂 | Run 永久 `Running` | 新增 60s 恢复扫描：90s 无心跳 Runner → Offline；超过 `MaxRunMinutes`（默认 120）→ Run Unknown + Task Failed + 通知 |
| 看板全量轮询 | 无变化也反复刷新 | SSE `/api/events` 实时触发，8s 轮询兜底 |
| 无 Diff 审阅 | 只能看 commit/stat，无法核对改动 | ChangeSet 存 patch（上限 512KB）；`/api/tasks/{id}/diff/{repoId}` + 前端 Diff 弹窗（增/删/块高亮） |
| 任务列表固定 100 条 | 任务增长后看不到更早任务 | API `limit/offset`；前端任务列表「Load more」逐步扩展到 1000 |
| 详情 patch 误加载 | 任务详情只为判断有无 diff 也会读完整 patch | 详情查询只投影 `DiffText.Length > 0`，patch 由 diff 接口按需加载 |
| 失败任务直接终止 | 偶发验证/环境问题需要人工重新发起 | `TaskRetryService` 按 `agents.maxAttempts`（默认 2）自动重新排队并生成新 Offer |
| 缺少运行时指标 | 无法观察队列/运行/Runner 状态 | `/metrics` 输出任务状态、Offer、Run、Runner、发布单、批量队列、SSE 订阅数 |
| 同仓并发合并 | 两个任务可能同时合并同一目标分支 | `IMergeQueue` 按 RepoId 串行化（PG advisory lock / SQLite 本地锁）；合并前读取 SCM checks，失败/取消则阻断并标记 PartiallyMerged |
| 合并前未同步主干 | 分支落后或冲突时直接合并 | `precheck`：本地或 Runner 执行 fetch/rebase/verify，通过后才 force-push 并合并；失败保持原分支 |
| 失败立即重试 | 环境抖动时连续打爆 Runner | `NextAttemptAt` + `QueueScheduler`：30s 起指数退避，最大 30min；到期才生成新 Offer |
| 任务卡在 Queued | Offer 被拒绝或过期后无人重新派发 | `QueueScheduler` 每 10s 扫描 Queued：无活跃 Offer/Run 时按亲和 Runner → 在线 Runner 重新 Offer |
| SCM 无实例无法联调 | 真实 GitLab/GitHub/Gitee 不可用时空接口回归 | 新增 SCM 契约测试：用 stub HTTP 校验 URL/Token/请求体/checks 解析；修正 GHE 主机被误判为 github.com 的问题 |

### 1.2 目标 KPI（建议纳入后续压测）

| 指标 | 建议目标 |
|---|---|
| `GET /api/tasks` p95 | < 150ms（1000 任务、单项目） |
| `GET /api/tasks/{id}` p95 | < 250ms（20 Run/500 Event 上限） |
| Agent 事件落库 | 每 Run ≤ 1/25 次写；批量 flush ≤ 250ms |
| SSE 单连接内存 | 有界 ≤ 256 事件缓冲 |
| 单 Runner 并发 | 默认 1（可配置），按 CPU/账号额度调整 |
| 任务排队 → 接单 | 取决于成员在线；Offer TTL 默认 30m |
| 卡死检测 | ≤ 60s 扫描周期 + 90s 心跳阈值 |

### 1.3 后续建议

1. 事件表按月分区/归档；详情只走最近窗口，历史走独立查询。
2. 日志/产物从 DB 迁移到 MinIO/S3，DB 只存 `objectKey + size + sha256`。
3. 任务列表增加 cursor 分页与 `status/project/owner` 组合索引。
4. PostgreSQL 连接池、`AsNoTracking` 读路径、批量写入（`COPY`/批处理）压测。
5. Runner 增加磁盘配额与 worktree 最大保留数，避免长期占用。
6. 多实例部署时 SSE/事件总线换 Redis/NATS，避免请求粘滞。

---

## 2. 自动化流程优化

### 2.1 当前闭环

```
需求 → 路由 → Task/TaskRepo → Offer → 接单 → Run
  → worktree/Agent → 验证 → commit/push → SCM Review
  → 合并策略 → 自动合并 → 发布单（可批量/审批）
  → 部署机执行 → 健康检查 → Verified/回滚
```

### 2.2 本轮流程增强

- **发布批量窗口**：`ScheduledRelease` 持久化队列；同项目/环境窗口内聚合任务，减少测试环境频繁发布。
- **环境锁 + 审批**：同一环境只允许一个待执行发布单；`publish.approval` 非 `none` 时必须 `publish approve`。
- **回滚**：发布单签名包含 Skill `rollback` 步骤，CLI `publish rollback` 可验证执行。
- **NeedsInput + 会话续接**：回答后复用 worktree，并按 Adapter 传 `Resume`（Claude `--resume`、Codex `exec resume`、OpenCode `--session`）。
- **Runner 恢复**：心跳过期/执行超时自动释放任务并通知，避免“看起来在跑”。
- **批量事件**：减少 DB/HTTP/SSE 放大，长任务更稳定。

### 2.3 仍建议补强

1. ~~重试退避~~：已实现 `NextAttemptAt` 指数退避 + `QueueScheduler` 统一重派（含拒绝/过期）；仍可区分“代码失败/环境失败”采用不同策略。
2. ~~Merge 前置复验~~：已实现本地与 Runner 两条 precheck 路径（fetch/rebase/verify/force-push）；真实远程仓库/多 Runner 仍需实例联调。
3. ~~Merge Queue~~：已按 RepoId 串行，SQLite 走本地锁、PostgreSQL 走 advisory lock；合并前检查 SCM checks。
4. ~~事件历史~~：已提供 `/api/tasks/{id}/events` 分页接口与前端 Full event log 弹窗。
5. ~~通知聚合~~：Outbox 分发时按“任务 + 事件 + 渠道”合并为一条聚合通知。
6. **发布列车**：跨项目依赖排序、冻结窗口、失败自动回滚（未做）。
7. **幂等/并发**：Offer 接受、发布结果、Webhook 使用条件更新/并发令牌，防重复执行（部分做）。

---

## 3. 前端交互与样式评审

### 3.1 已修复的高优先级问题

| 问题 | 影响 | 处理 |
|---|---|---|
| 每次刷新重建任务详情 | 正在输入的 `answerText` 被替换，焦点/内容丢失 | 详情 `detailKey` 去重 + `<textarea>` + `answerDraft` 草稿 + `Ctrl+Enter` |
| 状态 badge 覆盖不全 | `NeedsInput/Executed/RolledBack/Offline` 无样式，信息不可辨 | 补齐状态色与主题变量 |
| 只有深色主题 | 长时间使用/投屏不友好 | 深/浅主题切换，记忆到 localStorage |
| 任务列表无筛选 | 任务多时难找 | 标题/项目/模块/状态过滤 + 计数 |
| 发布单不可操作 | 审批/复制发布单需切 CLI | 看板直接 Approve / Copy JSON |
| 窄屏溢出 | header 输入/按钮挤压 | 响应式断点、flex 收缩、移动端单列 |
| 键盘/可访问性弱 | 无法键盘打开任务、焦点不明显 | 任务行 `tabindex` + Enter/Space、`:focus-visible`、`aria-label`、toast `aria-live` |
| 长文本溢出 | 事件/任务标题破坏布局 | ellipsis / `overflow-wrap` / `pre-wrap` |
| 错误提示原始 JSON | 用户看不懂 | 统一解析 `{error}` |
| 状态点始终绿色 | 离线仍显示正常 | 在线/离线 pill 与红点 |

### 3.2 样式规范建议

- 颜色全部走 CSS 变量（已做深/浅两套），新增状态只加变量，不写死色值。
- 状态 badge 保持“颜色 + 文本”，不依赖颜色单独传达信息。
- 卡片统一 `radius/line/shadow`；事件区使用等宽字体与 `pre-wrap`。
- 动效只保留 hover/active/theme 过渡，并遵循 `prefers-reduced-motion`。
- 表格/列表超过 200 行时使用虚拟滚动或分页；当前任务默认 100 条。
- token 输入使用密码框；SSE 通过 query token 是现状限制，生产建议改短期 ticket 或 cookie。

### 3.3 仍待完善

1. **并排 Diff**：当前是统一 patch 弹窗；可接 CodeMirror MergeView 做左右并排/按块评论。
2. ~~详情历史分页~~：已提供 Full event log 分页弹窗；任务详情仍只展示最近 8 条作为摘要。
3. **任务看板**：按状态分列、拖拽、批量操作。
4. **移动端**：当前响应式可用，但卡片较多；建议折叠为 Tab。
5. **OIDC + SSE**：EventSource 不能带 Authorization header，OIDC 模式需短期 ticket。
6. ~~通知去重/聚合~~：已按“任务 + 事件 + 渠道”在 Outbox 分发时聚合。

---

## 4. 验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verify-all.ps1 -BasePort 5260
```

结果：Release build、48 个测试、本地闭环、远程 Runner、RBAC、SSE、指标接口、Diff 接口、事件日志接口、工作区清洁全部通过。

---

## 5. 结论

本轮优化后，系统在单机/小团队规模下具备可用的性能与交互基础；下一阶段重点应从“功能接入”转向“压测 + 历史数据治理 + Diff 审阅 + 并发幂等”，并用真实 SCM/IdP/PostgreSQL 做联调。
