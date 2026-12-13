# Bootstrap 本地资源

版本：5.3.9。包含压缩 CSS、含 Popper 的 JavaScript bundle、对应 source map 和原始 MIT 许可证。

来源为 Bootstrap 官方 npm 包：
<https://registry.npmjs.org/bootstrap/-/bootstrap-5.3.9.tgz>。
下载时核对 npm 元数据的 SHA-512 完整性值，并核对官方入门文档给出的 CSS/JS SHA-384 SRI。
各文件 SHA-256 记录在 `manifest.json`，供环境检查脚本校验。

参考：[Bootstrap 官方入门](https://getbootstrap.com/docs/5.3/getting-started/introduction/)。
第三方许可见本目录的 `LICENSE`，不代表本组项目已选择相同许可证。

资源随仓库分发，后续页面使用本地静态文件路径，不依赖浏览器运行时连接 CDN。
