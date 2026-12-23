package local.calendar.today

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import android.graphics.Paint
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

fun heading(day: LocalDate): String = day.format(DateTimeFormatter.ofPattern("M月d日  EEEE", Locale.CHINA))

data class Task(val id: Long, val title: String, val ink: Int?, val daily: Boolean, val done: Boolean) {
    fun color(default: Int) = if (done) 0xff93999b.toInt() else ink ?: default
    fun flags() = Paint.ANTI_ALIAS_FLAG or if (done) Paint.STRIKE_THRU_TEXT_FLAG else 0
}

class Tasks(context: Context) : SQLiteOpenHelper(context, "today.db", null, 1) {
    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL("""CREATE TABLE task (
            id INTEGER PRIMARY KEY AUTOINCREMENT, start_day TEXT NOT NULL,
            title TEXT NOT NULL, ink INTEGER, daily INTEGER NOT NULL)""")
        db.execSQL("""CREATE TABLE completion (
            task_id INTEGER NOT NULL, day TEXT NOT NULL, PRIMARY KEY(task_id, day))""")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = error("Unsupported schema")

    fun list(day: LocalDate): List<Task> {
        val date = day.toString()
        val sql = """SELECT t.id, t.title, t.ink, t.daily, c.task_id FROM task t
            LEFT JOIN completion c ON c.task_id=t.id AND c.day=?
            WHERE t.start_day=? OR (t.daily=1 AND t.start_day<?) ORDER BY t.id"""
        return readableDatabase.rawQuery(sql, arrayOf(date, date, date)).use { cursor ->
            buildList {
                while (cursor.moveToNext()) {
                    add(Task(cursor.getLong(0), cursor.getString(1), if (cursor.isNull(2)) null else cursor.getInt(2),
                        cursor.getInt(3) == 1, !cursor.isNull(4)))
                }
            }
        }
    }

    fun save(day: LocalDate, id: Long, title: String, ink: Int?, daily: Boolean) {
        require(title.isNotBlank())
        val values = ContentValues().apply {
            put("title", title.trim())
            put("ink", ink)
        }
        if (id == 0L) {
            values.put("start_day", day.toString())
            values.put("daily", daily)
            writableDatabase.insertOrThrow("task", null, values)
        } else {
            check(writableDatabase.update("task", values, "id=?", arrayOf(id.toString())) == 1)
        }
    }

    fun mark(day: LocalDate, id: Long, done: Boolean) {
        val args = arrayOf(id.toString(), day.toString())
        if (done) writableDatabase.execSQL("INSERT OR IGNORE INTO completion(task_id,day) VALUES(?,?)", args)
        else writableDatabase.delete("completion", "task_id=? AND day=?", args)
    }
}
