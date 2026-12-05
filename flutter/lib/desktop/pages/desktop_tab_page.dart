import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_hbb/common.dart';
import 'package:flutter_hbb/common/widgets/dialog.dart';
import 'package:flutter_hbb/common/widgets/keyboard_shortcuts/shortcut_constants.dart';
import 'package:flutter_hbb/common/widgets/peer_thumbnail.dart';
import 'package:flutter_hbb/consts.dart';
import 'package:flutter_hbb/desktop/pages/desktop_home_page.dart';
import 'package:flutter_hbb/desktop/pages/desktop_setting_page.dart';
import 'package:flutter_hbb/desktop/pages/remote_page.dart';
import 'package:flutter_hbb/desktop/widgets/remote_toolbar.dart';
import 'package:flutter_hbb/desktop/widgets/tabbar_widget.dart';
import 'package:flutter_hbb/models/platform_model.dart';
import 'package:flutter_hbb/models/shortcut_model.dart';
import 'package:flutter_hbb/models/state_model.dart';
import 'package:get/get.dart';
import 'package:window_manager/window_manager.dart';

import '../../common/shared_state.dart';

class DesktopTabPage extends StatefulWidget {
  const DesktopTabPage({Key? key}) : super(key: key);

  @override
  State<DesktopTabPage> createState() => _DesktopTabPageState();

  static void onAddSetting(
      {SettingsTabKey initialPage = SettingsTabKey.general}) {
    try {
      DesktopTabController tabController = Get.find<DesktopTabController>();
      tabController.add(TabInfo(
          key: kTabLabelSettingPage,
          label: kTabLabelSettingPage,
          selectedIcon: Icons.build_sharp,
          unselectedIcon: Icons.build_outlined,
          page: DesktopSettingPage(
            key: const ValueKey(kTabLabelSettingPage),
            initialTabkey: initialPage,
          )));
    } catch (e) {
      debugPrintStack(label: '$e');
    }
  }

  // RustDesk Remote: a remote session opens as a tab of this window, beside
  // Home, so closing it returns to the device list instead of closing a
  // window of its own.
  static void onAddRemote(
    String id, {
    String? password,
    String loginMethod = '',
    bool? isSharedPassword,
    String? switchUuid,
    bool? forceRelay,
  }) {
    try {
      // The remote sub-window did this in DesktopRemoteScreen's constructor.
      // Input source 1 hands every keystroke to the rdev grab loop, which is
      // started here; without this call nothing typed reaches the peer.
      bind.mainInitInputSource();
      stateGlobal.getInputSource(force: true);
      final tabController = Get.find<DesktopTabController>();
      if (tabController.jumpToByKey(id)) {
        return;
      }
      ConnectionTypeState.init(id);
      tabController.add(TabInfo(
        key: id,
        label: getDesktopTabLabel(
            id, bind.mainGetPeerOptionSync(id: id, key: 'alias')),
        selectedIcon: Icons.desktop_windows_sharp,
        unselectedIcon: Icons.desktop_windows_outlined,
        onTabCloseButton: () async {
          if (await desktopTryShowTabAuditDialogCloseCancelled(
            id: id,
            tabController: tabController,
          )) {
            return;
          }
          tabController.closeBy(id);
        },
        page: RemotePage(
          key: ValueKey(id),
          id: id,
          password: password,
          loginMethod: loginMethod,
          isSharedPassword: isSharedPassword,
          switchUuid: switchUuid,
          forceRelay: forceRelay,
          toolbarState: ToolbarState(),
          tabController: tabController,
        ),
      ));
      updateRemoteCount(tabController);
    } catch (e) {
      debugPrintStack(label: '$e');
    }
  }

  static void updateRemoteCount(DesktopTabController c) =>
      RemoteCountState.find().value =
          c.state.value.tabs.where((t) => t.page is RemotePage).length;
}

class _DesktopTabPageState extends State<DesktopTabPage> {
  final tabController = DesktopTabController(tabType: DesktopTabType.main);

  _DesktopTabPageState() {
    RemoteCountState.init();
    Get.put<DesktopTabController>(tabController);
    tabController.add(TabInfo(
        key: kTabLabelHomePage,
        label: kTabLabelHomePage,
        selectedIcon: Icons.home_sharp,
        unselectedIcon: Icons.home_outlined,
        closable: false,
        page: DesktopHomePage(
          key: const ValueKey(kTabLabelHomePage),
        )));
    // RustDesk Remote: session tabs live in this window, so the main tab
    // controller carries the per-session bookkeeping the remote window used
    // to do on its own.
    tabController.onSelected = (key) {
      final page = tabController.widget(key);
      if (page is RemotePage) {
        // A tab is added before its page has run initState, so on a build
        // that selects eagerly the session shared state may not exist yet.
        try {
          bind.setCurSessionId(sessionId: page.ffi.sessionId);
          UnreadChatCountState.find(key).value = 0;
        } catch (e) {
          debugPrint('onSelected $key: $e');
        }
      }
      if (bind.isIncomingOnly()) {
        if (key == kTabLabelHomePage) {
          windowManager.setSize(getIncomingOnlyHomeSize());
          setResizable(false);
        } else {
          windowManager.setSize(getIncomingOnlySettingsSize());
          setResizable(true);
        }
      }
    };
    tabController.onRemoved = (_, key) {
      if (key != kTabLabelHomePage && key != kTabLabelSettingPage) {
        ConnectionTypeState.delete(key);
        stateGlobal.relativeMouseModeState.remove(key);
      }
      DesktopTabPage.updateRemoteCount(tabController);
    };
  }

  @override
  void initState() {
    super.initState();
    _seedKeyboardShortcuts();
    PeerThumbnails.init();
  }

  // RustDesk Remote: Ctrl+W closes the active tab, and inside a session only
  // the shortcut matcher can see that key. Turn the matcher on once, on a
  // profile that has never configured shortcuts; after that the user's own
  // choice stands.
  void _seedKeyboardShortcuts() {
    if (bind.mainGetLocalOption(key: kShortcutLocalConfigKey).isNotEmpty) {
      return;
    }
    ShortcutModel.setEnabled(true);
  }

  // Ctrl/Cmd+W outside a session. A session tab grabs the keyboard, so there
  // the same chord is matched by its own `close_tab` binding.
  void _closeCurrentTab() {
    final s = tabController.state.value;
    if (s.selected < 0 || s.selected >= s.tabs.length) return;
    final tab = s.tabs[s.selected];
    if (tab.page is RemotePage || !tab.closable) return;
    tabController.closeBy(tab.key);
  }

  /*
  bool _handleKeyEvent(KeyEvent event) {
    if (!mouseIn && event is KeyDownEvent) {
      print('key down: ${event.logicalKey}');
      shouldBeBlocked(_block, canBeBlocked);
    }
    return false; // allow it to propagate
  }
  */

  @override
  void dispose() {
    // HardwareKeyboard.instance.removeHandler(_handleKeyEvent);
    Get.delete<DesktopTabController>();

    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final tabWidget = Container(
        child: Scaffold(
            backgroundColor: Theme.of(context).colorScheme.background,
            body: DesktopTab(
              controller: tabController,
              tail: Offstage(
                offstage: bind.isIncomingOnly() || bind.isDisableSettings(),
                child: ActionIcon(
                  message: 'Settings',
                  icon: IconFont.menu,
                  onTap: DesktopTabPage.onAddSetting,
                  isClose: false,
                ),
              ),
            )));
    final resizableTabWidget = isMacOS || kUseCompatibleUiMode
        ? tabWidget
        : Obx(
            () => DragToResizeArea(
              resizeEdgeSize: stateGlobal.resizeEdgeSize.value,
              enableResizeEdges: windowManagerEnableResizeEdges,
              child: tabWidget,
            ),
          );
    return CallbackShortcuts(
      bindings: {
        SingleActivator(LogicalKeyboardKey.keyW,
            control: !isMacOS, meta: isMacOS): _closeCurrentTab,
      },
      child: resizableTabWidget,
    );
  }
}
