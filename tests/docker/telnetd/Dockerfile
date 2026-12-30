FROM alpine:3.21

RUN apk add --no-cache busybox-extras && \
    adduser -D -s /bin/sh testuser && \
    echo 'testuser:TEST_ONLY_pass123' | chpasswd

EXPOSE 23
CMD ["/usr/sbin/telnetd", "-F", "-p", "23", "-l", "/bin/login"]
