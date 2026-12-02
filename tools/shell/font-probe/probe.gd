extends Node

# The gate's control experiment: a bare Godot project with a Label that uses the **default theme font** and no font
# code of ours. If a headless run of this prints "FreeType: Error loading font", the noise is Godot's own; if it does
# not, any such line in the shell run comes from the shell's font assembly.
#
# Run: godot --headless --path tools/shell/font-probe --quit-after 120

func _ready() -> void:
	print("probe begin")
	var label := Label.new()
	label.text = "ASCII and CJK 创的"
	add_child(label)

	# What the platform answers for each family we would try, and what a SystemFont does with it. This is the fact the
	# shell's loader needs: a family whose path is empty must never be handed to FreeType.
	for family in ["PingFang SC", "Heiti SC", "Noto Sans CJK SC", "Noto Sans SC", "Sans-Serif"]:
		var path := OS.get_system_font_path(family)
		print("path '", family, "' = <", path, ">")
		var system_font := SystemFont.new()
		system_font.font_names = [family]
		print("   has 创=", system_font.has_char("创".unicode_at(0)), " family=<", system_font.get_font_name(), ">")

	print("probe end")
	get_tree().quit(0)
