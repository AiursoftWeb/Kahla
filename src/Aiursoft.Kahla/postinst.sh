#!/bin/sh
set -e
mkdir -p /var/lib/aiursoft-kahla
chown www-data:www-data /var/lib/aiursoft-kahla

# Bootstrap config if missing (matching Docker entrypoint pattern)
if [ ! -f /etc/aiursoft-kahla/appsettings.json ]; then
    cp /usr/share/aiursoft-kahla/appsettings.json /etc/aiursoft-kahla/appsettings.json
fi
# Replace /usr/share copy with symlink to /etc
rm -f /usr/share/aiursoft-kahla/appsettings.json
ln -sf /etc/aiursoft-kahla/appsettings.json /usr/share/aiursoft-kahla/appsettings.json
