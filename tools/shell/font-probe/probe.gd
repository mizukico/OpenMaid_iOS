extends Node

# The gate's control experiment: a bare Godot project with a Label that uses the **default theme font** and no font
# code of ours. If a headless run of this prints "FreeType: Error loading font", the noise is Godot's own; if it does
# not, any such line in the shell run comes from the shell's font assembly.
#
# It also asks the same questions the shell asks (`ThemeDB.fallback_font`, per-character glyph tests, a second label
# with a long CJK line), so that a font-cache companion line — `Condition "!_ensure_cache_for_size(fd, size, ffsd)"` —
# has the chance to appear here too. The gate only waives a line whose pattern the probe actually reproduced.
#
# Run: godot --headless --path tools/shell/font-probe --quit-after 120

func _ready() -> void:
	print("probe begin")

	# 1. A Label with the default theme font, drawing ASCII and CJK: the minimum that makes Godot shape glyphs.
	var label := Label.new()
	label.text = "ASCII and CJK 创的脉動"
	add_child(label)

	# 2. The engine's fallback font, queried the way the shell's self-check does.
	var fallback := ThemeDB.fallback_font
	if fallback != null:
		print("fallback family=<", fallback.get_font_name(), ">")
		for ch in ["创", "的", "A", "0"]:
			print("   fallback.has_char(", ch, ")=", fallback.has_char(ch.unicode_at(0)))
	else:
		print("fallback family=<none>")

	# 3. What the platform answers for each family the shell would try, and what a SystemFont does with it. This is the
	# fact the shell's loader relies on: a family whose path is empty must never be handed to FreeType.
	for family in ["PingFang SC", "Heiti SC", "Noto Sans CJK SC", "Noto Sans SC", "Sans-Serif"]:
		var path := OS.get_system_font_path(family)
		print("path '", family, "' = <", path, ">")
		var system_font := SystemFont.new()
		system_font.font_names = [family]
		print("   has 创=", system_font.has_char("创".unicode_at(0)), " family=<", system_font.get_font_name(), ">")

	# 4. A RichTextLabel parses and shapes on its own path, which is where the shell's body text goes.
	var rich := RichTextLabel.new()
	rich.bbcode_enabled = true
	rich.text = "SHELL OK | probe | 创的"
	add_child(rich)

	print("probe end")
	get_tree().quit(0)
