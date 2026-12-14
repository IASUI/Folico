<div align="center">

<img src="src/Folico.App/Assets/Folico.png" alt="Folico Logo" width="112" height="112" />

# Folico · 匣徽

**现代 Windows 11 原生文件夹图标管理、大视野透视样式与智能视觉识别工具**

基于 **WinUI 3 (.NET 8)** 与 **Rust 零依赖原生启动器** 构建 · 绿色便携 · 自动无损防黑图

[![Release](https://img.shields.io/github/v/release/IASUI/Folico?style=flat-square&color=3B82F6&label=最新版本)](https://github.com/IASUI/Folico/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/IASUI/Folico/release.yml?branch=main&style=flat-square&label=构建状态)](https://github.com/IASUI/Folico/actions)
[![Platform](https://img.shields.io/badge/平台-Windows%2010%2F11%20x64-06B6D4?style=flat-square)](#下载与安装)
[![License](https://img.shields.io/github/license/IASUI/Folico?style=flat-square&color=8B5CF6&label=开源协议)](LICENSE)

</div>

---

## ✨ 核心亮点

| 特性 | 说明 |
| :--- | :--- |
| **🛡️ 底层彻底防黑图（自动无损）** | 写入任何 ICO 时自动无损重编码为 6 尺寸 PNG 压缩 ICO（从 ~550 KB 压至 40–80 KB），并采用固定文件名原地原子替换，从根源杜绝 Windows `iconcache_256.db` 膨胀与黑块；同时自动清理残缺空 `desktop.ini`。 |
| **从图库选图标** | 选中文件夹，点击右侧「从图库选图标」。支持按名称或截图日期搜索、预览和应用。审查页和样式工坊也能使用图库。 |
| **智能自动设置** | 在工作台查看旧图和新图，确认要替换的图标。被排除且没有备选图的文件夹可恢复默认图标。 |
| **文件夹样式工坊** | 4 款经典外壳和 8 种排版，包括四宫格、单图大封面、双卡扇形、三联堆叠、左大右二、三列竖卡、拍立得和全景。 |
| **从 FolderIconManager 迁移** | 按现有图标引用和旧偏好匹配，导入图库、排除规则和可核实的目录设置。 |
| **🧠 真视觉图像识别排除库** | 采用 **透明边距自动裁剪 + 64-bit DCT pHash + dHash + HSV 色彩直方图 + 轮廓 IoU** 综合打分，支持严格度滑块，轻松识别并跳过不同分辨率、轻微边距偏移与色差的 Unity / Unreal / Flash 等默认引擎图标。 |
| **✂️ 1:1 方形截图直接生成 ICO** | 一键呼出全屏锁定 1:1 正方形选区，四角等比拉伸、方向键微调，双击或回车瞬间生成 6 尺寸无损透明 ICO 并直接应用到文件夹或收藏入库。 |
| **⚡ 0% 空闲 CPU 低占用监听** | 透视文件夹支持可选后台自动刷新：关闭 WinUI 3 主窗口后仅由 Rust 原生内核事件驱动（`< 3 MB` 内存、`0%` 空闲 CPU），目录增删图片自动刷新封面。 |
| **📦 绿色便携 · 零系统盘污染** | 安装根目录仅保留 `Folico.exe`、`app\`、`data\` 与 `cache\`，所有配置、排除库与收藏库均自包含在 `.\data\` 内，兼容自动迁移旧版数据，内置 `Stable / Beta` 双通道安全自更新。 |

---

## 📥 下载与安装

前往 [**GitHub Releases**](https://github.com/IASUI/Folico/releases/latest) 选择任意一种发行包（Windows 10 1809+ / Windows 11 x64）：

| 发行版本 | 文件名 | 运行库要求 | 适用人群 |
| :--- | :--- | :--- | :--- |
| **标准安装版（推荐）** | `Folico-Setup-win-x64.exe` | 自动检测并按需在线补装 | 大多数用户，免管理员安装、已装运行库自动跳过 |
| **精简绿色版** | `Folico-Portable-win-x64.zip` | 复用系统 .NET 8 Desktop + WinAppRuntime 1.7 | 已有运行库的极简便携用户（仅 ~12 MB） |
| **零依赖独立版** | `Folico-Standalone-win-x64.zip` | 无需任何系统运行库 | 干净系统、U 盘便携、解压双击直接运行 |

---

## 🧭 开源协议

本项目基于 [MIT License](LICENSE) 开源。
