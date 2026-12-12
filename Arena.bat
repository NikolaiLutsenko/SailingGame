@echo off
rem Arena: bot-vs-bot battles with a progress bar (Tools\Arena\arena_console.ps1, MECHANICS.md M20)
chcp 65001 >nul
where pwsh >nul 2>nul || (echo PowerShell 7 ^(pwsh^) is needed: winget install Microsoft.PowerShell & pause & exit /b 1)
pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tools\Arena\arena_console.ps1" %*
