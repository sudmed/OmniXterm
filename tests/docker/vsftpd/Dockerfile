FROM debian:bookworm-slim

RUN apt-get update && \
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        vsftpd \
        openssl \
        netcat-openbsd && \
    rm -rf /var/lib/apt/lists/* && \
    mkdir -p /var/run/vsftpd/empty /etc/ssl/private && \
    useradd -m -s /bin/bash testuser && \
    echo 'testuser:TEST_ONLY_pass123' | chpasswd && \
    mkdir -p /home/testuser/upload && \
    chown -R testuser:testuser /home/testuser/upload

COPY vsftpd.conf /etc/vsftpd.conf
COPY entrypoint.sh /entrypoint.sh
RUN sed -i 's/\r$//' /etc/vsftpd.conf /entrypoint.sh && \
    chmod +x /entrypoint.sh

EXPOSE 21 21100-21110
ENTRYPOINT ["/entrypoint.sh"]
