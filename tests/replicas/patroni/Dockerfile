FROM postgres:18
RUN apt-get update && apt-get install -y --no-install-recommends patroni etcd-server python3-etcd && rm -rf /var/lib/apt/lists/*
COPY patroni.yml /etc/cl-data-patroni.yml
USER postgres
ENTRYPOINT ["patroni", "/etc/cl-data-patroni.yml"]
