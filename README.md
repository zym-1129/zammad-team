# 小组工单系统

用 Python 和 Django 实现的课程实践项目。用户提出问题，处理人员接单、沟通并记录结果，用户最后评价。

**F01～F14 已实现，可在本机运行测试。** 包括登录、三角色权限、提单、查询、回复、状态、接单与改派、分类、优先级、截图、统计、用户管理和评价。实际验收范围见[开发计划与验收](docs/开发计划与验收.md)。

技术：Python 3.14、Django 5.2 LTS、SQLite、Django 模板、Bootstrap 5.3.9、Pillow、Waitress。无需 Docker、虚拟机、Redis、Node.js 或另装数据库。静态资源随仓库提供。

当前实现提交在 `feature/ticket-system` 分支，通过 Pull Request 评审；合并前请按下面的分支命令获取，`main` 仍可能只有环境与设计文件。合并后可使用主分支。

## 新电脑双击运行（Windows 10/11 64 位）

```powershell
git clone -b feature/ticket-system https://github.com/zym-1129/zammad-team.git
```

打开得到的文件夹，双击 **小组工单.exe**，点击 **启动本机服务**。首次自动释放内置环境、创建数据库与账号，成功后自动打开浏览器。**不需要另装 Python、数据库或依赖，也不需要先运行 setup.cmd。** 不要只复制 exe，保留整个仓库；下载源码 ZIP 时先全部解压。

启动器提供：

- **访问范围**：仅本机、当前局域网 IP、已连接的 Tailscale IP；默认仅本机。
- **启动本机服务 / 应用地址并重启**：选择主机地址和端口，保留原数据库切换服务。
- **复制共享地址**：发给队友，其他人访问同一台主机。
- **连接小组服务**：粘贴主机网址打开，队友不必另起数据库。
- **打开系统、停止服务、数据文件夹、创建桌面快捷方式**。

详细点击、自动建库、同一 Wi-Fi 与异地共享、防火墙、备份步骤见 **[双击启动与共享使用](docs/双击启动与共享使用.md)**。异地连接需要另行配置 Tailscale，不会自动安装 VPN 或开放防火墙。

Python 与依赖已封装在 `runtime/windows-x64.zip`，首次释放到工具目录 `Runtimes`；数据库、截图、密钥放在独立的 `Data`。默认工具目录有 D 盘时为 `D:\TicketSystemTools`，否则为用户目录下 `TicketSystemTools`。个人主机地址与连接偏好保存在本机 Data，不上传 GitHub。

## 源码开发启动（可选）

要编辑、调试 Python 代码，再安装 Python 3.14 和 Git，按[环境安装说明](docs/技术选型与环境安装.md)执行：

```powershell
Set-Location zammad-team
.\setup.cmd --demo
.\start.cmd
```

看到启动地址后打开浏览器，保持服务终端运行，按 Ctrl+C 停止。日常只需 start.cmd。自选工具目录时，setup/start 都带相同的 `--tools-root`。两种运行方式都使用相同规则定位 Data；已有服务占用端口时，不要重复启动。

### 演示账号

首次通过桌面启动器启动本机服务，或执行 `setup.cmd --demo` 时创建，初始密码均为 **`123456`**，仅用于本机练习。

| 身份 | 账号 |
| --- | --- |
| 管理员 | `admin` |
| 处理人员 | `agent` |
| 普通用户 | `user` |

初始账号按小组要求使用简单测试密码，网页新增/重置其他账号仍检查较强密码。重复执行演示初始化不会重置已有账号或工单。旧版本初始账号的更新步骤见管理员手册。共享前应创建自己的账号并停用演示账号，步骤见管理员手册。不要向公网开放课程演示服务。

## 使用与维护文档

- [双击启动与共享使用](docs/双击启动与共享使用.md)：无需安装 Python 的程序入口、主机地址选择、局域网和异地共用。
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
| `scripts/` | 源码开发安装、启动、环境检查 |
| `小组工单.exe`、`desktop/`、`runtime/` | Windows 启动器、可读源码、内置便携环境与校验信息 |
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

`main` 已启用保护：必须通过 PR，至少 1 位有写权限的其他成员审核批准；管理员也遵守，禁止强制推送和删除。尚未启用必需自动检查。队友需先接受仓库邀请，不能自行批准自己创建的 PR。详细规则见[仓库与参考资料](docs/仓库与参考资料.md)。

提交前会检查服务连接；检查失败时保留当前表单和截图，提示尚未发送，不会自动补发。实际发送途中断线可能无法确认是否保存，恢复后先核对记录。详见[停服提交测试记录](docs/停服提交测试记录.md)。
