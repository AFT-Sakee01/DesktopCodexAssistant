# WSL & GIT 看板

适用版本：2.0.1.34

左侧第十个标签展示当前用户的 WSL、Podman 应用与 Git 工作树，所有操作只改变查看目标和本机偏好。

## 从看板进入仓库

悬停浅蓝色标签展开。默认优先选择已运行的 Ubuntu，多台用户发行版运行时点“切换环境”轮换。选中的环境仅在本次会话有效。Docker Desktop 内部发行版不参与选择。看板列出当前发行版的架构、内核版本、Pod、应用容器状态和 Podman 提供的运行时长。

点“配置仓库”直达设置中的“WSL 仓库地址”。用 `|` 分隔最多 16 个可信本地工作树路径，例如 `~/src/app | /mnt/e/demo`。路径允许空格、中文与单引号。留空时按默认挂载规则把程序目录换算为 `/mnt/<盘符>/...`。使用自定义挂载点或独立安装目录时请填写实际路径。输入远程 URL、相对路径或含控制字符的路径会被拒绝。序号从 1 开始，看板箭头循环切换并通过宿主保存选择。所有发行版共用这组路径，`~/` 使用各自默认用户的家目录。

## 数据契约

- `WidgetForm` 持有 `WslGitCollector`，`OperationForm` 协调互斥、显隐和设置写回。`WslGitBoardForm` 只读取快照克隆。调度、挂起与超时见 [组件刷新规则](Component-Refresh-Rules.md)。
- 以系统目录中的 `wsl.exe --list --running --quiet` 取候选名单。查询只面向刚枚举到的用户发行版，枚举和执行之间若恰好停机，WSL 仍可能重启该环境。依赖发行版内的 sh、timeout、awk、Podman 与 Git。Podman 与 Git 独立报告不可用状态。
- `podman pod ps` 和 `podman ps -a --pod` 按 Pod 名关联，排除 infra 与独立容器。QQ、微信、百度网盘、夸克网盘、123 云盘显示中文名称，其余使用容器名。Degraded 按运行数解释为部分运行或应用已停。应用状态以容器进程为准，不判断窗口、登录和传输状态。
- Git 使用 porcelain v2 摘要和最近 100 条本地分支引用。↑ / ↓ 表示相对本地上游引用的领先和落后提交数。未设上游、首次提交前、分离 HEAD、读取超时各有独立提示。已暂存与已修改可重复计入同一路径，未跟踪按普通模式汇总，忽略子模块。无 fetch、checkout 或凭据查询。仅选择自己信任的工作树，Git 仍可能使用仓库配置中的内容过滤器。
- 路径作为单个转义的字面量经标准输入传入。应用不记录路径、分支名、命令原始输出或 stderr。运行快照只驻留内存，持久化仅用既有 settings.ini。schema 115 的键为 `WslGitRepositories`、`WslGitRepositoryNumber`、`WslGitBoardLeftDockEnabled`、`WslGitBoardLeftDockTabCenterY`、`WslGitBoardAutoHideSeconds`、`WslGitBoardScaleOverridePercent`、`WslGitBoardTransparencyOverridePercent`。旧顺序自动追加 `WslGit`，保留隐藏项。

## 验证入口

`--test-operation-panel` 检查多档缩放、切换与显示生命周期。`--render-wslgitboard --out <目录>` 输出离线样张。`--test-wslgit-live [--repo <WSL本地路径>]` 实读当前发行版和仓库，输出数量和结果，不输出仓库地址。
