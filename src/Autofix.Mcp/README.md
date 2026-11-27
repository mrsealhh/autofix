# Autofix.Mcp（占位）

M0 暂不暴露 MCP Server；该项目的目标是后续把控制平面能力开放给 Agent：

- `task.get_context`：获取任务、仓库、验收标准
- `task.report`：上报结构化结果
- `task.ask`：向负责人提问
- `publish.request`：申请发布
- `publish.status`：查询发布单与验证结果

实现时复用 `autofix-mcp` 的 stdio 模式（参考 gitpanel 的 MCP 服务端），
使用 PAT 连接控制平面，不直接访问数据库或 Runner。
