# tools

`cloudflared.exe` 体积较大，不放进 Git 仓库。

在项目根目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\download-cloudflared.ps1
```

便携安装包会自带这个文件，普通使用者不用单独下载。
