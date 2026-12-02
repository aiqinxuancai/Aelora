#!/bin/sh
cd "$(dirname "$0")" || exit 1
echo "Aria2Fast Web 启动后会自动打开浏览器。关闭此窗口将停止服务。"
exec ./Aria2Fast.Web "$@"
