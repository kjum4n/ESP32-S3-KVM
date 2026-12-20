@echo off
cd /d "%~dp0.."
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:S3-KVM.exe /r:AForge.dll /r:AForge.Video.dll /r:AForge.Video.DirectShow.dll Windows\Kvm.cs
