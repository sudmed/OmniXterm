FROM debian:bookworm-slim

RUN apt-get update && \
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        openssh-server \
        openssh-client \
        ca-certificates \
        netcat-openbsd && \
    rm -rf /var/lib/apt/lists/* && \
    mkdir -p /var/run/sshd && \
    useradd -m -s /bin/bash testuser && \
    echo 'testuser:TEST_ONLY_pass123' | chpasswd && \
    mkdir -p /home/testuser/upload /home/testuser/.ssh && \
    chown -R testuser:testuser /home/testuser/upload /home/testuser/.ssh && \
    chmod 700 /home/testuser/.ssh

COPY sshd_config /etc/ssh/sshd_config
COPY entrypoint.sh /entrypoint.sh
RUN sed -i 's/\r$//' /etc/ssh/sshd_config /entrypoint.sh && \
    chmod +x /entrypoint.sh

EXPOSE 22
ENTRYPOINT ["/entrypoint.sh"]
