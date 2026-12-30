FROM debian:bookworm-slim

RUN apt-get update && \
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        tigervnc-standalone-server \
        tigervnc-tools \
        xauth \
        netcat-openbsd && \
    rm -rf /var/lib/apt/lists/* && \
    mkdir -p /root/.vnc

COPY entrypoint.sh /entrypoint.sh
RUN sed -i 's/\r$//' /entrypoint.sh && \
    chmod +x /entrypoint.sh

EXPOSE 5901
ENTRYPOINT ["/entrypoint.sh"]
