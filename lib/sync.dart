import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;
import 'package:shared_preferences/shared_preferences.dart';

import 'db.dart';

enum SyncResult { ok, notLinked, unauthorized, offline }

/// Synchronise le carnet local avec le serveur Kridi, qui reçoit les messages
/// et vocaux WhatsApp du commerçant.
class SyncService {
  SyncService._();
  static final SyncService instance = SyncService._();

  static const _kUrl = 'sync_url';
  static const _kToken = 'sync_token';
  static const _kSince = 'sync_since';
  static const _kLast = 'sync_last';

  /// Client HTTP remplaçable dans les tests.
  @visibleForTesting
  http.Client client = http.Client();

  bool _running = false;
  final lastSync = ValueNotifier<DateTime?>(null);

  Future<SharedPreferences> get _prefs => SharedPreferences.getInstance();

  Future<bool> get isLinked async => ((await _prefs).getString(_kToken) ?? '').isNotEmpty;

  Future<String> get serverUrl async => (await _prefs).getString(_kUrl) ?? '';

  Future<void> loadLastSync() async {
    final ms = (await _prefs).getInt(_kLast);
    lastSync.value = ms == null ? null : DateTime.fromMillisecondsSinceEpoch(ms);
  }

  static String _clean(String url) => url.trim().replaceAll(RegExp(r'/+$'), '');

  /// Vérifie l'adresse et le jeton, puis les enregistre.
  Future<SyncResult> link(String url, String token) async {
    final base = _clean(url);
    try {
      final res = await client
          .get(Uri.parse('$base/api/customers'), headers: {'Authorization': 'Bearer ${token.trim()}'})
          .timeout(const Duration(seconds: 15));
      if (res.statusCode == 401) return SyncResult.unauthorized;
      if (res.statusCode != 200) return SyncResult.offline;
    } catch (_) {
      return SyncResult.offline;
    }
    final p = await _prefs;
    await p.setString(_kUrl, base);
    await p.setString(_kToken, token.trim());
    await p.remove(_kSince);
    return sync();
  }

  Future<void> unlink() async {
    final p = await _prefs;
    await p.remove(_kToken);
    await p.remove(_kSince);
    lastSync.value = null;
  }

  /// Synchronisation en arrière-plan, sans erreur visible (après chaque modification).
  void syncQuietly() => sync().ignore();

  Future<SyncResult> sync() async {
    final p = await _prefs;
    final base = p.getString(_kUrl) ?? '';
    final token = p.getString(_kToken) ?? '';
    if (base.isEmpty || token.isEmpty) return SyncResult.notLinked;
    if (_running) return SyncResult.ok;
    _running = true;
    final headers = {'Authorization': 'Bearer $token', 'Content-Type': 'application/json'};
    final db = AppDb.instance;
    try {
      // 1. Suppressions faites hors ligne.
      for (final (id, kind, remoteId) in await db.pendingDeletes()) {
        final path = kind == 'client' ? 'customers' : 'entries';
        final res = await client.delete(Uri.parse('$base/api/$path/$remoteId'), headers: headers);
        if (res.statusCode == 401) return SyncResult.unauthorized;
        if (res.statusCode == 204 || res.statusCode == 404) await db.clearPendingDelete(id);
      }

      // 2. Nouveaux clients puis nouvelles opérations saisis dans l'app.
      for (final c in await db.unsyncedClients()) {
        final res = await client.post(
          Uri.parse('$base/api/customers'),
          headers: headers,
          body: jsonEncode({'name': c.name, 'phone': c.phone}),
        );
        if (res.statusCode == 401) return SyncResult.unauthorized;
        if (res.statusCode == 201) await db.setClientRemoteId(c.id!, jsonDecode(res.body)['id'] as int);
      }
      for (final e in await db.unsyncedEntries()) {
        final res = await client.post(
          Uri.parse('$base/api/customers/${e.clientRemoteId}/entries'),
          headers: headers,
          body: jsonEncode({'amount': e.amount, 'note': e.note}),
        );
        if (res.statusCode == 401) return SyncResult.unauthorized;
        if (res.statusCode == 201) await db.setEntryRemoteId(e.id, jsonDecode(res.body)['id'] as int);
      }

      // 3. Tout ce qui a changé sur le serveur (dont les messages WhatsApp).
      final since = p.getString(_kSince);
      final uri = Uri.parse('$base/api/sync').replace(queryParameters: since == null ? null : {'since': since});
      final res = await client.get(uri, headers: headers);
      if (res.statusCode == 401) return SyncResult.unauthorized;
      if (res.statusCode != 200) return SyncResult.offline;
      final body = jsonDecode(res.body) as Map<String, dynamic>;
      for (final c in (body['customers'] as List).cast<Map<String, dynamic>>()) {
        await db.applyRemoteClient(
          c['id'] as int,
          c['name'] as String,
          (c['phone'] as String?) ?? '',
          c['deleted'] == true,
        );
      }
      for (final e in (body['entries'] as List).cast<Map<String, dynamic>>()) {
        await db.applyRemoteEntry(
          remoteId: e['id'] as int,
          clientRemoteId: e['customerId'] as int,
          amount: (e['amount'] as num).toDouble(),
          note: (e['note'] as String?) ?? '',
          date: DateTime.parse(e['createdAt'] as String).toLocal(),
          source: (e['source'] as String?) ?? 'App',
          deleted: e['deleted'] == true,
        );
      }
      await p.setString(_kSince, body['serverTime'] as String);
      final now = DateTime.now();
      await p.setInt(_kLast, now.millisecondsSinceEpoch);
      lastSync.value = now;
      db.changes.value++;
      return SyncResult.ok;
    } catch (_) {
      return SyncResult.offline;
    } finally {
      _running = false;
    }
  }
}
