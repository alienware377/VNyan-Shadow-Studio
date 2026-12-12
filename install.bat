@echo off
rem Shadow Studio installer launcher
rem Looks for your VNyan folder (or asks you to open it); asks for admin rights only if that folder needs them.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
