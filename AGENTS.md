# NetPress 项目说明

开始工作前，先读取仓库根目录的 `agent.md`，按其中的任务分工、SDK 契约及构建和测试门禁执行。高能力模型担任主管，判断难度并负责管理决策和核心实施。主管按交付物及共享上下文划分独立任务，根据工具支持自动匹配子代理模型和推理强度。合并需要重复探查的工作，向后续代理提供已有证据。

接续旧任务时，可从本机 Codex 记忆索引 `%USERPROFILE%\.codex\memories_v2\extensions\external_agent_import\resources\G--Development-Project-NetPress\MEMORY.md` 查找相关记录。阶段进度和分支状态以当前 Git 工作区为准。

本地宿主、文档站和编辑器原型的启动命令见 `.claude/launch.json`。从仓库根目录运行相应配置中的 `runtimeExecutable` 和 `runtimeArgs`。
