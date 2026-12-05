import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_hbb/common.dart';
import 'package:flutter_hbb/models/platform_model.dart';
import 'package:get/get.dart';
import 'package:path_provider/path_provider.dart';

/// RustDesk Remote: every device card carries the last picture of that
/// machine's screen, the way AnyDesk does. The picture is the remote's own
/// screenshot, asked for once a session has been up for a moment, and cached
/// on disk by peer id so a card still has it after a restart.
class PeerThumbnails {
  PeerThumbnails._();

  static const _folder = 'peer_thumbnails';
  static String? _dir;
  static final Map<String, String> _files = {};

  /// Bumped on every new picture, so the cards that watch it rebuild.
  static final RxInt revision = 0.obs;

  /// Session id -> peer id, for the captures this feature asked for. Anything
  /// not listed here is a screenshot the user took, and keeps its dialog.
  static final Map<String, String> _pending = {};

  static Future<void> init() async {
    if (!isDesktop) return;
    try {
      final base = await getApplicationSupportDirectory();
      final dir = Directory('${base.path}${Platform.pathSeparator}$_folder');
      if (!await dir.exists()) {
        await dir.create(recursive: true);
      }
      _dir = dir.path;
      await for (final entry in dir.list()) {
        if (entry is! File || !entry.path.endsWith('.png')) continue;
        final name = entry.uri.pathSegments.last;
        _files[name.substring(0, name.length - 4)] = entry.path;
      }
      revision.value++;
    } catch (e) {
      debugPrint('peer thumbnails: $e');
    }
  }

  static String? pathOf(String peerId) => _files[peerId];

  /// Ask the peer for one screenshot and keep it as this device's card image.
  /// Peers too old to support screenshots are skipped, and their card keeps
  /// the plain monitor.
  static void capture(SessionID sessionId, String peerId, int display) {
    if (_dir == null || peerId.isEmpty) return;
    try {
      if (bind.sessionGetCommonSync(
              sessionId: sessionId,
              key: 'is_screenshot_supported',
              param: '') !=
          'true') {
        return;
      }
      _pending[sessionId.toString()] = peerId;
      bind.sessionTakeScreenshot(sessionId: sessionId, display: display);
    } catch (e) {
      _pending.remove(sessionId.toString());
      debugPrint('peer thumbnail capture: $e');
    }
  }

  /// True when the arriving screenshot is one this feature asked for. It is
  /// then saved without a dialog.
  static bool consume(SessionID sessionId, String msg) {
    final peerId = _pending.remove(sessionId.toString());
    if (peerId == null) return false;
    if (msg.isNotEmpty) {
      debugPrint('peer thumbnail: $msg');
      bind.sessionHandleScreenshot(sessionId: sessionId, action: '2');
      return true;
    }
    final path = '$_dir${Platform.pathSeparator}$peerId.png';
    () async {
      final res = await bind.sessionHandleScreenshot(
          sessionId: sessionId, action: '0:$path');
      if (res.isNotEmpty) {
        debugPrint('peer thumbnail save failed: $res');
        return;
      }
      _files[peerId] = path;
      await FileImage(File(path)).evict();
      revision.value++;
    }();
    return true;
  }
}

/// The cached picture of a peer's screen, or nothing when there is none yet.
class PeerThumbnail extends StatelessWidget {
  final String peerId;
  const PeerThumbnail({Key? key, required this.peerId}) : super(key: key);

  @override
  Widget build(BuildContext context) {
    return Obx(() {
      final rev = PeerThumbnails.revision.value;
      final path = PeerThumbnails.pathOf(peerId);
      if (path == null) return const SizedBox.shrink();
      return Image.file(
        File(path),
        key: ValueKey('$path#$rev'),
        fit: BoxFit.cover,
        cacheWidth: 440,
        gaplessPlayback: true,
        errorBuilder: (_, __, ___) => const SizedBox.shrink(),
      );
    });
  }
}
