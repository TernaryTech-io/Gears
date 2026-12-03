#!/bin/sh
# Runs Gears as the owner of /app/data, so a folder mounted from the host (GEARS_DATA_PATH) stays
# its owner's and Gears can write it. Started as root only to set that up; Gears never runs as root.
set -eu
data=/app/data

if [ "$(id -u)" = 0 ]; then
    uid=$(stat -c %u "$data")
    gid=$(stat -c %g "$data")
    if [ "$uid" = 0 ]; then
        # A folder Docker made for the mount (root's): Gears' own user takes it.
        chown app:app "$data"
    elif [ "$uid" != "$(id -u app)" ] || [ "$gid" != "$(id -g app)" ]; then
        # The host's owner: the app user takes its ids (-o: the image may have a user with them).
        groupmod -o -g "$gid" app
        usermod -o -u "$uid" -g "$gid" app
        chown -R app:app /home/app
    fi
    export HOME=/home/app
    exec setpriv --reuid=app --regid=app --init-groups "$@"
fi

# Started as another user (compose's user:): it must be able to write /app/data already.
exec "$@"
