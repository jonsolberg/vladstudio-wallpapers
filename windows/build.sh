#!/bin/sh
# Builds Vladstudio-Windows.exe (.NET Framework 4.x) with Mono's C# compiler: apt install mono-devel
# WEBVIEW2 is the unpacked NuGet package Microsoft.Web.WebView2 (sign-in window); it is downloaded if not set.
set -e
cd "$(dirname "$0")"
mkdir -p ../out
if [ -z "$WEBVIEW2" ]; then
  WEBVIEW2=$(mktemp -d)
  curl -fsSL -o "$WEBVIEW2/p.zip" https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.2792.45
  unzip -q "$WEBVIEW2/p.zip" -d "$WEBVIEW2"
fi
LIB=$(dirname "$(find "$WEBVIEW2" -path '*net4*' -name Microsoft.Web.WebView2.WinForms.dll | head -1)")
[ "$LIB" != . ] || LIB=$WEBVIEW2
loader() { find "$WEBVIEW2" -path "*win-$1/native/WebView2Loader.dll" | head -1; }
mcs -nologo -optimize+ -target:winexe -platform:anycpu -sdk:4.5 -win32icon:app.ico -codepage:utf8 \
    -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Web.Extensions.dll -r:System.Security.dll \
    -r:"$LIB/Microsoft.Web.WebView2.Core.dll" -r:"$LIB/Microsoft.Web.WebView2.WinForms.dll" \
    -res:"$LIB/Microsoft.Web.WebView2.Core.dll",Microsoft.Web.WebView2.Core.dll \
    -res:"$LIB/Microsoft.Web.WebView2.WinForms.dll",Microsoft.Web.WebView2.WinForms.dll \
    -res:"$(loader x64)",loader-x64.dll -res:"$(loader x86)",loader-x86.dll -res:"$(loader arm64)",loader-arm64.dll \
    -out:../out/Vladstudio-Windows.exe Wallpapers.cs Site.cs SignIn.cs Gallery.cs SelfTest.cs
