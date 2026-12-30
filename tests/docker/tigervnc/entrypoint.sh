#!/bin/sh
set -eu

mkdir -p /root/.vnc
printf 'TEST_ONLY_vnc\n' | vncpasswd -f > /root/.vnc/passwd
chmod 600 /root/.vnc/passwd

exec Xvnc :1 \
    -geometry 800x600 \
    -depth 24 \
    -rfbport 5901 \
    -rfbauth /root/.vnc/passwd \
    -localhost no \
    -SecurityTypes VncAuth
