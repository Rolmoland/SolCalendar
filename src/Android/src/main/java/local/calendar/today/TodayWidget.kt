package local.calendar.today

import android.app.AlarmManager
import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.Build
import android.widget.RemoteViews
import android.widget.RemoteViewsService
import java.time.LocalDate
import java.time.ZoneId

val Context.appearance get() = getSharedPreferences("widget", Context.MODE_PRIVATE)
val Context.defaultInk get() = appearance.getInt("ink", Color.WHITE)

class TodayWidget : AppWidgetProvider() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            Intent.ACTION_BOOT_COMPLETED, Intent.ACTION_MY_PACKAGE_REPLACED, Intent.ACTION_DATE_CHANGED,
            Intent.ACTION_TIMEZONE_CHANGED, Intent.ACTION_TIME_CHANGED, REFRESH -> refresh(context)
            else -> super.onReceive(context, intent)
        }
    }

    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) = refresh(context)

    override fun onDisabled(context: Context) {
        context.getSystemService(AlarmManager::class.java).cancel(refreshAction(context))
    }

    companion object {
        private const val REFRESH = "local.calendar.today.REFRESH"
        private const val FIXED = PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE

        private fun refreshAction(context: Context) = PendingIntent.getBroadcast(context, 0,
            Intent(context, TodayWidget::class.java).setAction(REFRESH), FIXED)

        @Suppress("DEPRECATION")
        fun refresh(context: Context) {
            val manager = AppWidgetManager.getInstance(context)
            val ids = manager.getAppWidgetIds(ComponentName(context, TodayWidget::class.java))
            if (ids.isEmpty()) return
            val day = LocalDate.now()
            val ink = context.defaultInk
            val alpha = context.appearance.getInt("opacity", 85) * 255 / 100
            val mutable = if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
            val edit = Intent(context, EditActivity::class.java)
            val views = RemoteViews(context.packageName, R.layout.widget).apply {
                setInt(R.id.panel, "setBackgroundColor", Color.argb(alpha, 23, 36, 39))
                setTextViewText(R.id.date, heading(day))
                for (id in listOf(R.id.date, R.id.add, R.id.refresh, R.id.empty)) setTextColor(id, ink)
                setOnClickPendingIntent(R.id.date, PendingIntent.getActivity(context, 0, Intent(context, TodayActivity::class.java), FIXED))
                setOnClickPendingIntent(R.id.add, PendingIntent.getActivity(context, 1, edit, FIXED))
                setOnClickPendingIntent(R.id.refresh, refreshAction(context))
                setEmptyView(R.id.tasks, R.id.empty)
                if (Build.VERSION.SDK_INT >= 31) {
                    // Send the header and rows in one update so a day change cannot reuse stale rows.
                    val items = RemoteViews.RemoteCollectionItems.Builder().setHasStableIds(true).setViewTypeCount(1)
                    for (task in Tasks(context).use { it.list(day) }) {
                        items.addItem(task.id, context.taskRow(day, task))
                    }
                    setRemoteAdapter(R.id.tasks, items.build())
                } else {
                    setRemoteAdapter(R.id.tasks, Intent(context, TaskListService::class.java))
                }
                setPendingIntentTemplate(R.id.tasks, PendingIntent.getActivity(context, 2, edit,
                    PendingIntent.FLAG_UPDATE_CURRENT or mutable))
            }
            manager.updateAppWidget(ids, views)
            if (Build.VERSION.SDK_INT < 31) manager.notifyAppWidgetViewDataChanged(ids, R.id.tasks)
            val midnight = day.plusDays(1).atStartOfDay(ZoneId.systemDefault()).toInstant().toEpochMilli()
            context.getSystemService(AlarmManager::class.java).set(AlarmManager.RTC, midnight, refreshAction(context))
        }
    }
}

class TaskListService : RemoteViewsService() {
    override fun onGetViewFactory(intent: Intent): RemoteViewsFactory = object : RemoteViewsFactory {
        private var rows = emptyList<Task>()
        private var day = LocalDate.now()
        override fun onCreate() = Unit
        override fun onDestroy() = Unit
        override fun onDataSetChanged() {
            day = LocalDate.now()
            rows = Tasks(applicationContext).use { it.list(day) }
        }
        override fun getCount() = rows.size
        override fun getViewTypeCount() = 1
        override fun getLoadingView(): RemoteViews? = null
        override fun hasStableIds() = true
        override fun getItemId(position: Int) = rows.getOrNull(position)?.id ?: -1L
        override fun getViewAt(position: Int) = rows.getOrNull(position)?.let { taskRow(day, it) }
    }
}

private fun Context.taskRow(day: LocalDate, row: Task): RemoteViews {
    val target = Intent().putExtra("id", row.id).putExtra("day", day.toString())
    return RemoteViews(packageName, R.layout.row).apply {
        setTextViewText(R.id.check, if (row.done) "☑" else "☐")
        setContentDescription(R.id.check, if (row.done) "取消完成" else "标记完成")
        setTextColor(R.id.check, row.color(defaultInk))
        setTextViewText(R.id.title, (if (row.daily) "↻ " else "") + row.title)
        setTextColor(R.id.title, row.color(defaultInk))
        setInt(R.id.title, "setPaintFlags", row.flags())
        setOnClickFillInIntent(R.id.title, target)
        setOnClickFillInIntent(R.id.check, Intent(target).putExtra("done", !row.done))
    }
}
