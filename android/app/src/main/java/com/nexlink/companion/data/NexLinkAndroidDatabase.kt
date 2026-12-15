package com.nexlink.companion.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper

data class TrustedPcRecord(
    val deviceId: String,
    val deviceName: String,
    val certFingerprint: String,
    val lastHost: String,
    val controlPort: Int,
    val transferPort: Int,
    val pairedAtMs: Long,
    val lastConnectedMs: Long,
    val autoReconnect: Boolean
)

class NexLinkAndroidDatabase(context: Context) :
    SQLiteOpenHelper(context, "nexlink_companion.db", null, 1) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS trusted_pcs (
                device_id TEXT PRIMARY KEY,
                device_name TEXT NOT NULL,
                cert_fingerprint TEXT NOT NULL,
                last_host TEXT NOT NULL,
                control_port INTEGER NOT NULL,
                transfer_port INTEGER NOT NULL,
                paired_at_ms INTEGER NOT NULL,
                last_connected_ms INTEGER NOT NULL,
                auto_reconnect INTEGER NOT NULL DEFAULT 1
            );
            """.trimIndent()
        )
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS muted_packages (
                package_name TEXT PRIMARY KEY
            );
            """.trimIndent()
        )
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    fun upsertTrustedPc(pc: TrustedPcRecord) {
        val cv = ContentValues().apply {
            put("device_id", pc.deviceId)
            put("device_name", pc.deviceName)
            put("cert_fingerprint", pc.certFingerprint)
            put("last_host", pc.lastHost)
            put("control_port", pc.controlPort)
            put("transfer_port", pc.transferPort)
            put("paired_at_ms", pc.pairedAtMs)
            put("last_connected_ms", pc.lastConnectedMs)
            put("auto_reconnect", if (pc.autoReconnect) 1 else 0)
        }
        writableDatabase.insertWithOnConflict("trusted_pcs", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
    }

    fun getTrustedPcs(): List<TrustedPcRecord> {
        val out = mutableListOf<TrustedPcRecord>()
        readableDatabase.rawQuery("SELECT * FROM trusted_pcs ORDER BY last_connected_ms DESC", null).use { c ->
            while (c.moveToNext()) {
                out += TrustedPcRecord(
                    deviceId = c.getString(c.getColumnIndexOrThrow("device_id")),
                    deviceName = c.getString(c.getColumnIndexOrThrow("device_name")),
                    certFingerprint = c.getString(c.getColumnIndexOrThrow("cert_fingerprint")),
                    lastHost = c.getString(c.getColumnIndexOrThrow("last_host")),
                    controlPort = c.getInt(c.getColumnIndexOrThrow("control_port")),
                    transferPort = c.getInt(c.getColumnIndexOrThrow("transfer_port")),
                    pairedAtMs = c.getLong(c.getColumnIndexOrThrow("paired_at_ms")),
                    lastConnectedMs = c.getLong(c.getColumnIndexOrThrow("last_connected_ms")),
                    autoReconnect = c.getInt(c.getColumnIndexOrThrow("auto_reconnect")) != 0
                )
            }
        }
        return out
    }

    fun removeTrustedPc(deviceId: String) {
        writableDatabase.delete("trusted_pcs", "device_id = ?", arrayOf(deviceId))
    }

    fun isPackageMuted(packageName: String): Boolean {
        readableDatabase.rawQuery(
            "SELECT 1 FROM muted_packages WHERE package_name = ? LIMIT 1",
            arrayOf(packageName)
        ).use { return it.moveToFirst() }
    }

    fun setPackageMuted(packageName: String, muted: Boolean) {
        if (muted) {
            val cv = ContentValues().apply { put("package_name", packageName) }
            writableDatabase.insertWithOnConflict("muted_packages", null, cv, SQLiteDatabase.CONFLICT_IGNORE)
        } else {
            writableDatabase.delete("muted_packages", "package_name = ?", arrayOf(packageName))
        }
    }
}
