# PureRDP 更新日志

本文件只保留最近一次更新；更早记录见 [历史更新日志](CHANGELOG_HISTORY.md)。项目介绍与使用说明见 [README.md](README.md) 和 [README.zh-CN.md](README.zh-CN.md)。

## 2.2.0 更新

### 2026-12-16

- 修复连接质量监测反复探测时 Windows 事件句柄持续累积的问题，减少长时间保持远程连接时的资源占用。
- 多个标签页和预览窗口最多同时执行 8 个后台 Ping 探测。取消监测后，尚未开始的 TCP 备用探测会跳过。
