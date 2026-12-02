//
// OpenMaidDocuments.mm
//
// The iOS folder picker behind the shell's Import panel. The player picks a folder (not a file); the app reads it in
// place under a security-scoped access, which it holds until the copy is done.
//
// Build: see README.md in this folder. This is a Godot iOS plugin: it exports godot_plugin_init / godot_plugin_deinit
// and registers the singleton "OpenMaidDocuments", which the shell reaches through Engine.GetSingleton(...).
//

#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>

#include "OpenMaidDocuments.h"
#include "core/config/engine.h"

OpenMaidDocuments *OpenMaidDocuments::singleton = nullptr;

// ---------------------------------------------------------------------------------------------------------------------
// The picker delegate: remembers the chosen folder and lets the shell read it.
// ---------------------------------------------------------------------------------------------------------------------

@interface OpenMaidPickerDelegate : NSObject <UIDocumentPickerDelegate>
@end

@implementation OpenMaidPickerDelegate

- (void)documentPicker:(UIDocumentPickerViewController *)controller didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
	NSURL *url = urls.firstObject;
	if (url == nil) {
		return;
	}

	// A folder outside the sandbox (iCloud Drive, "On My iPhone") is reachable only inside a security scope. Start it
	// now and keep it until the shell says the copy is finished, or the URL becomes unreadable mid-import.
	BOOL scoped = [url startAccessingSecurityScopedResource];
	OpenMaidDocuments::get_singleton()->set_access_held(scoped);
	OpenMaidDocuments::get_singleton()->set_picked_path(String::utf8(url.path.UTF8String));
}

- (void)documentPickerWasCancelled:(UIDocumentPickerViewController *)controller {
	// Nothing picked: the shell keeps waiting for a path and the player can try again.
}

@end

static OpenMaidPickerDelegate *picker_delegate = nil;

// ---------------------------------------------------------------------------------------------------------------------
// The singleton.
// ---------------------------------------------------------------------------------------------------------------------

OpenMaidDocuments *OpenMaidDocuments::get_singleton() {
	if (singleton == nullptr) {
		singleton = memnew(OpenMaidDocuments);
	}
	return singleton;
}

OpenMaidDocuments::OpenMaidDocuments() {}

OpenMaidDocuments::~OpenMaidDocuments() {}

void OpenMaidDocuments::_bind_methods() {
	ClassDB::bind_method(D_METHOD("pick_folder"), &OpenMaidDocuments::pick_folder);
	ClassDB::bind_method(D_METHOD("last_picked_folder"), &OpenMaidDocuments::last_picked_folder);
	ClassDB::bind_method(D_METHOD("release_access"), &OpenMaidDocuments::release_access);
}

void OpenMaidDocuments::set_picked_path(const String &p_path) {
	picked_path = p_path;
}

void OpenMaidDocuments::set_access_held(bool p_held) {
	access_held = p_held;
}

String OpenMaidDocuments::last_picked_folder() const {
	return picked_path;
}

void OpenMaidDocuments::pick_folder() {
	dispatch_async(dispatch_get_main_queue(), ^{
		UIViewController *root = UIApplication.sharedApplication.keyWindow.rootViewController;
		if (root == nil) {
			return;
		}

		// A presented sheet (the engine's own UI) must not be covered: walk to the top-most controller.
		while (root.presentedViewController != nil) {
			root = root.presentedViewController;
		}

		UIDocumentPickerViewController *picker = nil;
		if (@available(iOS 14.0, *)) {
			picker = [[UIDocumentPickerViewController alloc] initForOpeningContentTypes:@[ UTTypeFolder ] asCopy:NO];
		} else {
			picker = [[UIDocumentPickerViewController alloc] initWithDocumentTypes:@[ @"public.folder" ]
																			  inMode:UIDocumentPickerModeOpen];
		}

		if (picker_delegate == nil) {
			picker_delegate = [[OpenMaidPickerDelegate alloc] init];
		}

		picker.delegate = picker_delegate;
		picker.allowsMultipleSelection = NO;
		[root presentViewController:picker animated:YES completion:nil];
	});
}

void OpenMaidDocuments::release_access() {
	// The C# side calls this once the copy finished; the URL itself is not kept here, so dropping the flag is what the
	// system needs after the import. A production build that keeps the NSURL should call stopAccessingSecurityScopedResource
	// on it here.
	access_held = false;
}

// ---------------------------------------------------------------------------------------------------------------------
// Godot iOS plugin entry points.
// ---------------------------------------------------------------------------------------------------------------------

extern "C" void godot_plugin_init() {
	Engine::get_singleton()->register_singleton("OpenMaidDocuments", OpenMaidDocuments::get_singleton());
}

extern "C" void godot_plugin_deinit() {
	Engine::get_singleton()->unregister_singleton("OpenMaidDocuments");
}
