package local.calendar.today

import android.app.Activity
import android.app.AlertDialog
import android.appwidget.AppWidgetManager
import android.content.ComponentName
import android.content.Intent
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.WindowManager
import android.widget.*
import java.time.LocalDate

private val green = Color.rgb(0, 111, 86)
private val palette = listOf(Color.WHITE, Color.BLACK, 0xfffa7169.toInt(), 0xffffb649.toInt(),
    0xff44c39a.toInt(), 0xff619ef0.toInt(), 0xffbc92ed.toInt())
private val names = listOf("白色", "黑色", "红色", "橙色", "绿色", "蓝色", "紫色")
private fun Activity.dp(value: Int) = (resources.displayMetrics.density * value).toInt()
private fun Activity.column() = LinearLayout(this).apply {
    orientation = LinearLayout.VERTICAL
    setPadding(dp(16), dp(16), dp(16), dp(16))
}
private fun Activity.label(value: String, size: Float = 16f) = TextView(this).apply {
    text = value
    textSize = size
    gravity = Gravity.CENTER_VERTICAL
    minHeight = dp(46)
    setTextColor(Color.rgb(26, 45, 42))
}
private fun Activity.action(value: String, click: () -> Unit) = Button(this, null, android.R.attr.borderlessButtonStyle).apply {
    text = value
    setTextColor(green)
    setOnClickListener { click() }
}
private fun Activity.swatches(initial: Int?, allowDefault: Boolean, select: (Int?) -> Unit): LinearLayout {
    val row = LinearLayout(this)
    val colors = if (allowDefault) listOf(null) + palette else palette
    fun paint(chosen: Int?) {
        colors.forEachIndexed { index, color ->
            val item = row.getChildAt(index) as TextView
            item.isSelected = color == chosen
            item.text = if (color == null) "A" else if (item.isSelected) "✓" else ""
            item.setTextColor(if (color == Color.BLACK) Color.WHITE else Color.BLACK)
            item.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(color ?: Color.WHITE)
                setStroke(dp(if (item.isSelected) 3 else 1), if (item.isSelected) green else Color.LTGRAY)
            }
        }
    }
    colors.forEach { color ->
        val item = TextView(this).apply {
            gravity = Gravity.CENTER
            contentDescription = if (color == null) "默认颜色" else names[palette.indexOf(color)]
            setOnClickListener { paint(color); select(color) }
        }
        row.addView(item, LinearLayout.LayoutParams(0, dp(30), 1f).apply { setMargins(dp(2), dp(8), dp(2), dp(8)) })
    }
    paint(initial)
    return row
}

class TodayActivity : Activity() {
    private lateinit var list: LinearLayout
    private lateinit var date: TextView

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        val root = column()
        root.setOnApplyWindowInsetsListener { view, insets ->
            view.setPadding(dp(16), insets.systemWindowInsetTop + dp(8), dp(16), insets.systemWindowInsetBottom + dp(8))
            insets
        }
        date = label("", 21f)
        root.addView(LinearLayout(this).apply {
            addView(date, LinearLayout.LayoutParams(0, dp(52), 1f))
            addView(action("＋ 添加") { startActivity(Intent(this@TodayActivity, EditActivity::class.java)) })
        })
        list = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        root.addView(ScrollView(this).apply { addView(list) }, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        root.addView(action("小组件外观") { appearanceDialog() })
        root.addView(action("添加到桌面") {
            val manager = AppWidgetManager.getInstance(this)
            if (!manager.isRequestPinAppWidgetSupported || !manager.requestPinAppWidget(
                    ComponentName(this, TodayWidget::class.java), null, null)) {
                Toast.makeText(this, "请从桌面小组件列表添加「今日清单」", Toast.LENGTH_LONG).show()
            }
        })
        setContentView(root)
    }

    override fun onResume() {
        super.onResume()
        render()
        TodayWidget.refresh(this)
    }

    private fun render() {
        val day = LocalDate.now()
        date.text = heading(day)
        list.removeAllViews()
        val rows = Tasks(this).use { it.list(day) }
        if (rows.isEmpty()) list.addView(label("今天还没有任务"))
        rows.forEach { task ->
            val row = layoutInflater.inflate(R.layout.row, list, false)
            val ink = task.color(Color.DKGRAY)
            row.findViewById<TextView>(R.id.check).apply {
                text = if (task.done) "☑" else "☐"
                setTextColor(ink)
                setOnClickListener {
                    if (day == LocalDate.now()) Tasks(context).use { it.mark(day, task.id, !task.done) }
                    render()
                    TodayWidget.refresh(context)
                }
            }
            row.findViewById<TextView>(R.id.title).apply {
                text = (if (task.daily) "↻ " else "") + task.title
                setTextColor(if (ink == Color.WHITE) Color.DKGRAY else ink)
                paintFlags = task.flags()
                setOnClickListener {
                    startActivity(Intent(context, EditActivity::class.java).putExtra("id", task.id).putExtra("day", day.toString()))
                }
            }
            list.addView(row)
        }
    }

    private fun appearanceDialog() {
        val content = column()
        var ink = defaultInk
        val slider = SeekBar(this).apply { max = 100; progress = appearance.getInt("opacity", 85) }
        val preview = label(heading(LocalDate.now())).apply { gravity = Gravity.CENTER }
        fun update() {
            preview.setTextColor(ink)
            preview.setBackgroundColor(Color.argb(slider.progress * 255 / 100, 23, 36, 39))
        }
        slider.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(view: SeekBar, progress: Int, fromUser: Boolean) = update()
            override fun onStartTrackingTouch(view: SeekBar) = Unit
            override fun onStopTrackingTouch(view: SeekBar) = Unit
        })
        update()
        content.addView(preview)
        content.addView(label("背景不透明度"))
        content.addView(slider)
        content.addView(label("默认文字颜色"))
        content.addView(swatches(ink, false) { ink = it!!; update() })
        AlertDialog.Builder(this).setTitle("小组件外观").setView(content).setNegativeButton("取消", null)
            .setPositiveButton("保存") { _, _ ->
                appearance.edit().putInt("ink", ink).putInt("opacity", slider.progress).apply()
                TodayWidget.refresh(this)
            }.show()
    }
}

class EditActivity : Activity() {
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        val today = LocalDate.now()
        val id = intent.getLongExtra("id", 0L)
        val task = if (id == 0L) null else Tasks(this).use { db -> db.list(today).find { it.id == id } }
        if (id != 0L && (task == null || intent.getStringExtra("day") != today.toString())) {
            TodayWidget.refresh(this)
            finish()
            return
        }
        if (task != null && intent.hasExtra("done")) {
            Tasks(this).use { it.mark(today, id, intent.getBooleanExtra("done", false)) }
            TodayWidget.refresh(this)
            finish()
            return
        }
        val root = column()
        val input = EditText(this).apply {
            hint = "任务内容"
            setSingleLine()
            setText(task?.title.orEmpty())
            setSelection(text.length)
        }
        val daily = CheckBox(this).apply { text = "每天重复" }
        var ink = task?.ink
        root.addView(label(if (task?.daily == true) "编辑整个每日任务" else heading(today), 18f))
        root.addView(input)
        root.addView(swatches(ink, true) { ink = it })
        if (task == null) root.addView(daily)
        fun save() {
            if (input.text.isBlank()) { input.error = "请输入任务内容"; return }
            try {
                Tasks(this).use { it.save(today, id, input.text.toString(), ink, daily.isChecked) }
            } catch (error: android.database.SQLException) {
                input.error = "保存失败，请检查剩余空间后重试"
                return
            }
            TodayWidget.refresh(this)
            finish()
        }
        root.addView(LinearLayout(this).apply {
            gravity = Gravity.END
            addView(action("取消") { finish() })
            addView(action("保存") { save() })
        })
        input.setOnEditorActionListener { _, _, _ -> save(); true }
        setContentView(ScrollView(this).apply { addView(root) })
        window.setLayout((resources.displayMetrics.widthPixels * 0.94).toInt().coerceAtMost(dp(410)), -2)
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE)
        input.requestFocus()
    }
}
