# Windows x64 内置环境

`windows-x64.zip` 随仓库提供完整运行环境，供根目录的 `小组工单.exe` 校验和释放。无需用户安装 Python 或在线安装依赖，不能只复制 exe 而遗漏本目录。

- Python 3.14.6：来自 [Python 官方嵌入发行包](https://www.python.org/ftp/python/3.14.6/python-3.14.6-embed-amd64.zip)。
- Django、Pillow、Waitress 及传递依赖：版本与根目录 requirements.txt 一致。
- SHA256、原包来源、大小和依赖列表：见 windows-x64.json。
- Python LICENSE.txt 及所有依赖的许可证、署名文件保留在 ZIP 内。

包内没有业务数据库、截图、密钥、个人 IP、开发虚拟环境或本机账号数据。运行时首次释放到工具目录的 Runtimes 独立子目录，业务数据另存在 Data。

修改依赖后，用 desktop/build_portable.py 重建并验证。具体运行、共享和开发构建说明见[双击启动与共享使用](../docs/双击启动与共享使用.md)。
