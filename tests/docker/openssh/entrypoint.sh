#!/bin/sh
set -eu

ssh-keygen -A >/dev/null 2>&1

if [ -d /shared-keys ]; then
    if [ ! -f /shared-keys/test_ed25519 ]; then
        tmp_key="/shared-keys/.tmp_ed25519_$$"
        ssh-keygen -q -t ed25519 -N "" -C "TEST_ONLY_OMNIXTERM_EPHEMERAL_KEY" -f "$tmp_key"
        mv -n "$tmp_key" /shared-keys/test_ed25519 2>/dev/null || rm -f "$tmp_key"
        mv -n "${tmp_key}.pub" /shared-keys/test_ed25519.pub 2>/dev/null || rm -f "${tmp_key}.pub"
    fi

    if [ -f /shared-keys/test_ed25519.pub ]; then
        cp /shared-keys/test_ed25519.pub /home/testuser/.ssh/authorized_keys
        chown testuser:testuser /home/testuser/.ssh/authorized_keys
        chmod 600 /home/testuser/.ssh/authorized_keys
    fi
fi

exec /usr/sbin/sshd -D -e
