#!/bin/sh
set -eu

ALLOWED="${ALLOWED_CIDRS:-all}"

allow_lines() {
  if [ "$ALLOWED" = "all" ]; then
    echo "    allow all;"
  else
    old_ifs=$IFS
    IFS=','
    for cidr in $ALLOWED; do
      cidr=$(echo "$cidr" | xargs)
      [ -n "$cidr" ] && echo "    allow $cidr;"
    done
    IFS=$old_ifs
    echo "    deny all;"
  fi
}

cat > /etc/nginx/nginx.conf <<EOF
worker_processes 1;

events { worker_connections 1024; }

http {
  include /etc/nginx/mime.types;
  default_type application/octet-stream;
  access_log /dev/stdout;
  error_log /dev/stderr warn;
  server_tokens off;
  client_max_body_size 1m;

  add_header X-Content-Type-Options "nosniff" always;
  add_header X-Frame-Options "DENY" always;
  add_header Referrer-Policy "strict-origin-when-cross-origin" always;

  server {
    listen 80;
    server_name _;

    location / {
$(allow_lines)
      proxy_pass http://dmz:80;
      proxy_http_version 1.1;
      proxy_set_header Host \$host;
      proxy_set_header X-Real-IP \$remote_addr;
      proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
      proxy_set_header X-Forwarded-Proto \$scheme;
    }
  }

  server {
    listen 8099;
    server_name _;

    location / {
$(allow_lines)
      proxy_pass http://sms-gateway:8080;
      proxy_http_version 1.1;
      proxy_set_header Host \$host;
      proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
    }
  }
}
EOF

nginx -t
exec nginx -g 'daemon off;'
