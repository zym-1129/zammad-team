# 工作区约定

继续任务前，请先阅读 `协作约定.md`、`README.md` 和当前任务涉及的设计文档。

- 当前项目是小组自行设计的轻量工单系统，已确认实现 F01～F14；当前 F01～F14 已有业务实现与本机测试，后续修改应保持权限、事务和持久化规则。
- Zammad 仅作参考，旧项目已移出工作区。不要恢复旧安装指南、源码、开发容器或初始化账号。
- 技术选型已确认：Python 3.14、Django 5.2 LTS、SQLite、Django 模板、Bootstrap 5；Waitress 用于 Windows 共享演示，Pillow 用于图片处理。
- 环境依赖由 requirements.txt 固定，Bootstrap 使用已校验的本地静态资源。不要因旧环境要求 Ruby、Elasticsearch、Docker 或虚拟机。
- 无需图形界面操作时退出电脑操控，使用后台命令；完成必要的界面操作后及时释放控制。
- 安装环境时完整准备依赖并验证，软件分目录管理；不升级 Windows 版本，不自动重启。
- 文档面向从 GitHub clone 后首次使用的新成员，管理员、使用者的步骤要具体到按钮、输入、终端位置和成功标志。
- 修改需求时同步维护 README、功能、页面、权限、数据和验收文档，区分已确认范围与设计草案、已实现与待实现。
- 删除或移动前核对绝对路径，保护其他项目和个人数据；源码参考、数据库与备份保存在仓库外。
- 不提交密钥、密码、个人数据库或运行数据；同步 GitHub 时确认目标为小组自己的仓库。

- Windows 普通使用入口是小组工单.exe，完整便携环境在 runtime/windows-x64.zip；desktop/Launcher.cs 与 desktop/server.py 是可维护源码。升级依赖须重建便携包并实际验收，保持 settings.example.json、双击启动与共享使用、README 和两份手册一致。
- 本机服务默认仅本机；共享地址由用户选择，个人 IP 与连接偏好放 Data/desktop-settings.json，不能提交个人网络配置或自动修改防火墙。
