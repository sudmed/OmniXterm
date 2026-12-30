#!/bin/sh
set -eu

if [ ! -f /etc/ssl/private/vsftpd.pem ]; then
    openssl req -x509 -nodes -days 1 -newkey rsa:2048 \
        -keyout /etc/ssl/private/vsftpd.pem \
        -out /etc/ssl/private/vsftpd.pem \
        -subj "/CN=TEST_ONLY_omnixterm_vsftpd" >/dev/null 2>&1
    chmod 600 /etc/ssl/private/vsftpd.pem
fi

exec /usr/sbin/vsftpd /etc/vsftpd.conf
