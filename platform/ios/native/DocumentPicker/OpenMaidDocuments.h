//
// OpenMaidDocuments.h
//
// A tiny iOS bridge that exposes a folder picker to the shell as the Godot singleton "OpenMaidDocuments".
// The shell only needs two calls and one string:
//
//   pick_folder()             -> opens UIDocumentPickerViewController in folder mode (no copy; reads in place)
//   last_picked_folder()      -> "" until the player picks, then the folder's file-system path
//   release_access()          -> drops the security-scoped access granted for that folder
//
// The C# side is overlay/godot/shell/Ios/Shell/ImportPanel.cs; it checks Engine.HasSingleton("OpenMaidDocuments"),
// so a build without this bridge simply falls back to a path text field.
//
// NOTE: reference implementation. It is compiled by the iOS build (Xcode), not by the managed build in this repository.
//

#pragma once

#include "core/object/class_db.h"
#include "core/string/ustring.h"

class OpenMaidDocuments : public Object {
	GDCLASS(OpenMaidDocuments, Object);

	static OpenMaidDocuments *singleton;

	String picked_path;
	bool access_held = false;

protected:
	static void _bind_methods();

public:
	static OpenMaidDocuments *get_singleton();

	void pick_folder();
	String last_picked_folder() const;
	void release_access();

	// Called from the picker delegate (main thread).
	void set_picked_path(const String &p_path);
	void set_access_held(bool p_held);

	OpenMaidDocuments();
	~OpenMaidDocuments();
};
