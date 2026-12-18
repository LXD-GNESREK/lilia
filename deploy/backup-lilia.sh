#!/usr/bin/env bash
set -euo pipefail
umask 077

CONFIG_FILE="${LILIA_BACKUP_ENV:-/etc/lilia/backup.env}"
if [[ ! -f "$CONFIG_FILE" ]]; then
    echo "ERROR: Backup config file not found: $CONFIG_FILE" >&2
    exit 1
fi

# shellcheck disable=SC1090
source "$CONFIG_FILE"

: "${DB_PATH:?DB_PATH must be set in $CONFIG_FILE}"
: "${OCI_BUCKET_NAME:?OCI_BUCKET_NAME must be set in $CONFIG_FILE}"
: "${OCI_NAMESPACE:?OCI_NAMESPACE must be set in $CONFIG_FILE}"

OCI_AUTH_MODE="${OCI_AUTH_MODE:-instance_principal}"
RCLONE_REMOTE="${RCLONE_REMOTE:-}"
LOCAL_RETENTION_DAYS="${LOCAL_RETENTION_DAYS:-7}"
LOCAL_STAGING_DIR="${LOCAL_STAGING_DIR:-/var/backups/lilia}"

if [[ ! -f "$DB_PATH" ]]; then
    echo "ERROR: SQLite database not found at $DB_PATH" >&2
    exit 1
fi

TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
TMP_DIR="$(mktemp -d /tmp/lilia-backup-XXXXXX)"
trap 'rm -rf "$TMP_DIR"' EXIT

TMP_DB="${TMP_DIR}/lilia-${TIMESTAMP}.db"
ARCHIVE_NAME="lilia-${TIMESTAMP}.db.gz"
ARCHIVE_PATH="${TMP_DIR}/${ARCHIVE_NAME}"
CHECKSUM_NAME="${ARCHIVE_NAME}.sha256"
CHECKSUM_PATH="${TMP_DIR}/${CHECKSUM_NAME}"

# 1. Consistent online WAL snapshot (NEVER use raw cp on a live SQLite DB)
sqlite3 "$DB_PATH" ".backup '${TMP_DB}'"

# 2. Verify SQLite integrity before compression and upload
INTEGRITY_RESULT="$(sqlite3 "$TMP_DB" "PRAGMA integrity_check;")"
if [[ "$INTEGRITY_RESULT" != "ok" ]]; then
    echo "ERROR: SQLite integrity_check failed for snapshot: $INTEGRITY_RESULT" >&2
    exit 1
fi

# 3. Compress snapshot and generate SHA-256 checksum
gzip -9 -c "$TMP_DB" > "$ARCHIVE_PATH"
(cd "$TMP_DIR" && sha256sum "$ARCHIVE_NAME" > "$CHECKSUM_NAME")

# 4. Upload to OCI Object Storage (write-only / no-overwrite, NEVER deletes remote objects)
upload_oci_object() {
    local object_name="$1"
    local file_path="$2"

    if [[ "$OCI_AUTH_MODE" == "instance_principal" ]]; then
        oci os object put \
            --auth instance_principal \
            --namespace "$OCI_NAMESPACE" \
            --bucket-name "$OCI_BUCKET_NAME" \
            --name "$object_name" \
            --file "$file_path" \
            --no-overwrite
    else
        oci os object put \
            --namespace "$OCI_NAMESPACE" \
            --bucket-name "$OCI_BUCKET_NAME" \
            --name "$object_name" \
            --file "$file_path" \
            --no-overwrite
    fi
}

OBJECT_PREFIX="backups/${TIMESTAMP}"
upload_oci_object "${OBJECT_PREFIX}/${ARCHIVE_NAME}" "$ARCHIVE_PATH"
upload_oci_object "${OBJECT_PREFIX}/${CHECKSUM_NAME}" "$CHECKSUM_PATH"

# 5. Optional secondary mirror via rclone (copy only, never sync/delete)
if [[ -n "$RCLONE_REMOTE" ]]; then
    rclone copy "$ARCHIVE_PATH" "${RCLONE_REMOTE%/}/${OBJECT_PREFIX}/"
    rclone copy "$CHECKSUM_PATH" "${RCLONE_REMOTE%/}/${OBJECT_PREFIX}/"
fi

# 6. Keep local staging copies briefly and prune only expired local files
mkdir -p "$LOCAL_STAGING_DIR"
cp "$ARCHIVE_PATH" "${LOCAL_STAGING_DIR}/${ARCHIVE_NAME}"
cp "$CHECKSUM_PATH" "${LOCAL_STAGING_DIR}/${CHECKSUM_NAME}"
find "$LOCAL_STAGING_DIR" -maxdepth 1 -type f \( -name 'lilia-*.db.gz' -o -name 'lilia-*.db.gz.sha256' \) -mtime +"$LOCAL_RETENTION_DAYS" -delete

echo "OK: Lilia backup ${OBJECT_PREFIX}/${ARCHIVE_NAME} verified and uploaded."
