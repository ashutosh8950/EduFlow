#!/bin/sh
set -eu

# Demo-only certificates. They are generated into the named Docker volume and
# are never written to the repository.
cert_dir=/certs
ca_key="$cert_dir/ca.key"
ca_crt="$cert_dir/ca.crt"
server_key="$cert_dir/server.key"
server_csr="$cert_dir/server.csr"
server_crt="$cert_dir/server.crt"
extensions=/tmp/eduflow-server-ext.cnf

apk add --no-cache openssl >/dev/null
mkdir -p "$cert_dir"

if [ -e "$ca_key" ] || [ -e "$ca_crt" ] || [ -e "$server_key" ] || [ -e "$server_crt" ]; then
    if [ ! -f "$ca_key" ] || [ ! -f "$ca_crt" ] || [ ! -f "$server_key" ] || [ ! -f "$server_crt" ]; then
        echo "The demo certificate volume is incomplete; remove it and retry." >&2
        exit 1
    fi

    chmod 0600 "$ca_key" "$server_key"
    chmod 0644 "$ca_crt" "$server_crt"
    chown 0:0 "$ca_key" "$ca_crt"
    chown 10001:10001 "$server_key" "$server_crt"
    exit 0
fi

umask 077
openssl genrsa -out "$ca_key" 4096
openssl req -x509 -new -sha256 -days 365 \
    -key "$ca_key" \
    -out "$ca_crt" \
    -subj "/CN=EduFlow Demo CA"

openssl genrsa -out "$server_key" 2048
openssl req -new \
    -key "$server_key" \
    -out "$server_csr" \
    -subj "/CN=db"

cat > "$extensions" <<'EOF'
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
subjectAltName = DNS:db,DNS:localhost
EOF

openssl x509 -req -sha256 -days 365 \
    -in "$server_csr" \
    -CA "$ca_crt" \
    -CAkey "$ca_key" \
    -CAcreateserial \
    -out "$server_crt" \
    -extfile "$extensions"

rm -f "$server_csr" "$cert_dir/ca.srl" "$extensions"
chmod 0600 "$ca_key" "$server_key"
chmod 0644 "$ca_crt" "$server_crt"
chown 0:0 "$ca_key" "$ca_crt"
chown 10001:10001 "$server_key" "$server_crt"
