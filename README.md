# 小组工单系统

用 Python 和 Django 实现的课程实践项目。用户提出问题，处理人员接单、沟通并记录结果，用户最后评价。

**F01～F14 已实现，可在本机运行测试。** 包括登录、三角色权限、提单、查询、回复、状态、接单与改派、分类、优先级、截图、统计、用户管理和评价。实际验收范围见[开发计划与验收](docs/开发计划与验收.md)。

技术：Python 3.14、Django 5.2 LTS、SQLite、Django 模板、Bootstrap 5.3.9、Pillow、Waitress。无需 Docker、虚拟机、Redis、Node.js 或另装数据库。静态资源随仓库提供。

当前实现提交在 `feature/ticket-system` 分支，通过 Pull Request 评审；合并前请按下面的分支命令获取，`main` 仍可能只有环境与设计文件。合并后可使用主分支。

## 新电脑首次运行（Windows）

先安装 Python 3.14 和 Git，具体点击步骤见[技术选型与环境安装](docs/技术选型与环境安装.md)。在 PowerShell 执行：

```powershell
git clone -b feature/ticket-system https://github.com/zym-1129/zammad-team.git
Set-Location zammad-team
.\setup.cmd --demo
.\start.cmd
```

等待安装输出 `Setup complete`，启动后打开 **[http://127.0.0.1:8000](http://127.0.0.1:8000)**。服务窗口保持打开，按 `Ctrl+C` 停止。以后启动只运行 `start.cmd`。

默认把虚拟环境与数据放在 `D:\TicketSystemTools`；没有 D 盘则使用用户目录下的 `TicketSystemTools`。可指定目录，但安装和启动必须一致：

```powershell
.\setup.cmd --demo --tools-root 'C:\TicketSystemTools'
.\start.cmd --tools-root 'C:\TicketSystemTools'
```

### 演示账号

仅执行 `setup.cmd --demo` 时创建，初始密码均为 **`123456`**，仅用于本机练习。

| 身份 | 账号 |
| --- | --- |
| 管理员 | `admin` |
| 处理人员 | `agent` |
| 普通用户 | `user` |

初始账号按小组要求使用简单测试密码，网页新增/重置其他账号仍检查较强密码。重复执行演示初始化不会重置已有账号或工单。旧版本初始账号的更新步骤见管理员手册。共享前应创建自己的账号并停用演示账号，步骤见管理员手册。不要向公网开放课程演示服务。

## 使用与维护文档

- [管理员操作手册](docs/管理员操作手册.md)：首次安装、创建账号、分工、共享访问、停机和备份。
- [使用者操作手册](docs/使用者操作手册.md)：普通用户和处理人员逐步点击、完整演练。
- [技术选型与环境安装](docs/技术选型与环境安装.md)：依赖、工具目录、VS Code、配置变量和故障排查。
- [功能需求](docs/功能需求.md)、[页面与操作流程](docs/页面与操作流程.md)、[角色与权限](docs/角色与权限.md)。
- [数据设计草案（已落地说明）](docs/数据设计草案.md)、[界面设计](docs/界面设计.md)、[开发计划与验收](docs/开发计划与验收.md)。
- [仓库与参考资料](docs/仓库与参考资料.md)、[协作约定](协作约定.md)、[自动化约定](AGENTS.md)。

## 代码结构与验证

| 路径 | 内容 |
| --- | --- |
| `config/` | Django 配置、URL、WSGI |
| `helpdesk/models.py`、`migrations/` | 模型与数据库迁移 |
| `helpdesk/forms.py`、`services.py` | 输入校验、权限、事务和业务操作 |
| `helpdesk/views/` | 工单与用户页面 |
| `templates/`、`static/` | 界面与本地资源 |
| `scripts/` | 安装、启动、环境检查 |
| `helpdesk/tests/` | 权限、并发和业务测试 |

仓库根目录 PowerShell 验证（路径按自己的工具目录调整）：

```powershell
$Python = 'D:\TicketSystemTools\Environments\team-ticket\Scripts\python.exe'
$env:TICKET_DATA_DIR = 'D:\TicketSystemTools\Data'
& $Python manage.py check
& $Python manage.py test helpdesk.tests --noinput
```

测试使用独立测试数据库，不清空运行中的业务库。业务数据在工具目录 `Data`，包含数据库、截图和本地密钥；正常关闭后会保留，**GitHub 不保存这些数据**。两人共用数据时连接同一台主机；各自启动则各有一套数据。

## 协作与边界

本仓库独立维护，Zammad 仅作业务参考，未复制其应用源码。项目许可证待小组选择，Bootstrap 保留原 MIT 许可证。

每项修改建功能分支，经 Pull Request 合并到 `main`。源码和迁移入库，密码、数据库、截图、备份、虚拟环境留在仓库外。第一版不包含邮件、微信、公开注册、自动推送、重开/删除工单或公网生产部署。
