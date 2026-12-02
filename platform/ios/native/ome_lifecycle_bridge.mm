//
//  ome_lifecycle_bridge.mm
//  OpenMaid iOS — native lifecycle mount point (platform/ios, 移植运行时).
//
//  What this is
//  ------------
//  iOS's own application notifications fire on every background/resume switch, while Godot's
//  NOTIFICATION_APPLICATION_RESUMED was measured to drop an event (2 switches -> paused=2 resumed=1 on an
//  iPhone 17 / iOS 27.2.1 through LiveContainer). The port therefore listens here as well, and calls into
//  managed code through the exported C symbol `ome_ios_lifecycle_event(int)`.
//
//  Integration (the build side does this once per export; nothing else is needed)
//  ----------------------------------------------------------------------------
//  1. Add this file to the generated Xcode target's "Compile Sources" (Godot's iOS export project).
//  2. That is all: the class registers itself in +load. `+[OmeLifecycleBridge install]` is idempotent and may be
//     called explicitly if a build prefers an explicit order.
//  3. The C symbol comes from `NativeLifecycleBridge.OnNativeEvent` ([UnmanagedCallersOnly]) in the NativeAOT
//     static-linked library; the host calls `NativeLifecycleBridge.Install` at startup so the export is kept.
//
//  NOT COMPILED HERE: this repository's checks run on Windows, which has no UIKit. The file is delivered as
//  source for the macOS/iOS build; its first real compile is the CI iOS build.
//
//  Event numbers must match Ome.Platform.Ios.NativeLifecycleEvent:
//    1 didEnterBackground, 2 willEnterForeground, 3 didBecomeActive, 4 willResignActive, 5 willTerminate
//

#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// Defined in managed code (NativeAOT export). Declared weak so a build that links the bridge without the
// managed side still starts instead of failing at load.
void ome_ios_lifecycle_event(int32_t kind) __attribute__((weak_import));

#ifdef __cplusplus
}
#endif

static void OmeEmitLifecycle(int32_t kind) {
    if (ome_ios_lifecycle_event == NULL) {
        // The managed platform layer is not in this binary (a spike, or a build without it): do nothing.
        return;
    }
    ome_ios_lifecycle_event(kind);
}

@interface OmeLifecycleBridge : NSObject
+ (void)install;
@end

@implementation OmeLifecycleBridge

+ (void)install {
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        NSNotificationCenter *center = [NSNotificationCenter defaultCenter];
        // The application's own notifications, whichever object posts them (Godot's delegate does not need to
        // know about this file).
        [center addObserverForName:UIApplicationDidEnterBackgroundNotification
                            object:nil
                             queue:nil
                        usingBlock:^(NSNotification *note) {
                            OmeEmitLifecycle(1);  // DidEnterBackground: the suspension window starts
                        }];
        [center addObserverForName:UIApplicationWillEnterForegroundNotification
                            object:nil
                             queue:nil
                        usingBlock:^(NSNotification *note) {
                            OmeEmitLifecycle(2);  // WillEnterForeground
                        }];
        [center addObserverForName:UIApplicationDidBecomeActiveNotification
                            object:nil
                             queue:nil
                        usingBlock:^(NSNotification *note) {
                            OmeEmitLifecycle(3);  // DidBecomeActive
                        }];
        [center addObserverForName:UIApplicationWillResignActiveNotification
                            object:nil
                             queue:nil
                        usingBlock:^(NSNotification *note) {
                            OmeEmitLifecycle(4);  // WillResignActive
                        }];
        [center addObserverForName:UIApplicationWillTerminateNotification
                            object:nil
                             queue:nil
                        usingBlock:^(NSNotification *note) {
                            OmeEmitLifecycle(5);  // WillTerminate (iOS may not send this)
                        }];
    });
}

// Registered automatically when the class is loaded into the app image: adding the file is the whole integration.
+ (void)load {
    [OmeLifecycleBridge install];
}

@end
