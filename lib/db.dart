import 'package:flutter/foundation.dart';
import 'package:path/path.dart';
import 'package:sqflite/sqflite.dart';

class Client {
  final int? id;
  final String name;
  final String phone;
  final double balance; // ch7al ba9i 3lih (crédit - paiements)

  Client({this.id, required this.name, required this.phone, this.balance = 0});
}

class Entry {
  final int? id;
  final int clientId;
  final double amount; // > 0 = crédit (khda), < 0 = paiement (khlles)
  final String note;
  final DateTime date;
  final bool fromWhatsApp;

  Entry({
    this.id,
    required this.clientId,
    required this.amount,
    this.note = '',
    required this.date,
    this.fromWhatsApp = false,
  });
}

/// Ligne locale pas encore envoyée au serveur.
class PendingEntry {
  final int id;
  final int clientRemoteId;
  final double amount;
  final String note;
  PendingEntry(this.id, this.clientRemoteId, this.amount, this.note);
}

class AppDb {
  AppDb._();
  static final AppDb instance = AppDb._();
  Database? _db;

  /// Incrémenté à chaque changement venu de la synchronisation, pour rafraîchir l'écran.
  final changes = ValueNotifier<int>(0);

  Future<Database> get db async {
    _db ??= await openDatabase(
      join(await getDatabasesPath(), 'kridi.db'),
      version: 2,
      onCreate: (d, _) async {
        await d.execute(
          'CREATE TABLE clients(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, phone TEXT NOT NULL, remote_id INTEGER)',
        );
        await d.execute(
          'CREATE TABLE entries(id INTEGER PRIMARY KEY AUTOINCREMENT, client_id INTEGER NOT NULL, amount REAL NOT NULL, note TEXT, date INTEGER NOT NULL, remote_id INTEGER, source TEXT)',
        );
        await d.execute('CREATE INDEX idx_entries_client ON entries(client_id)');
        await _createV2(d);
      },
      onUpgrade: (d, from, _) async {
        if (from < 2) {
          await d.execute('ALTER TABLE clients ADD COLUMN remote_id INTEGER');
          await d.execute('ALTER TABLE entries ADD COLUMN remote_id INTEGER');
          await d.execute('ALTER TABLE entries ADD COLUMN source TEXT');
          await _createV2(d);
        }
      },
    );
    return _db!;
  }

  /// v2 : synchronisation avec le serveur (bot WhatsApp).
  static Future<void> _createV2(Database d) async {
    await d.execute('CREATE UNIQUE INDEX idx_clients_remote ON clients(remote_id)');
    await d.execute('CREATE UNIQUE INDEX idx_entries_remote ON entries(remote_id)');
    // Suppressions faites hors ligne, à transmettre au serveur.
    await d.execute(
      'CREATE TABLE pending_deletes(id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, remote_id INTEGER NOT NULL)',
    );
  }

  Future<List<Client>> clients({String query = ''}) async {
    final rows = await (await db).rawQuery(
      '''
      SELECT c.id, c.name, c.phone, COALESCE(SUM(e.amount), 0) AS balance
      FROM clients c LEFT JOIN entries e ON e.client_id = c.id
      WHERE c.name LIKE ? OR c.phone LIKE ?
      GROUP BY c.id ORDER BY balance DESC, c.name
    ''',
      ['%$query%', '%$query%'],
    );
    return rows
        .map(
          (r) => Client(
            id: r['id'] as int,
            name: r['name'] as String,
            phone: r['phone'] as String,
            balance: (r['balance'] as num).toDouble(),
          ),
        )
        .toList();
  }

  Future<int> clientCount() async =>
      Sqflite.firstIntValue(await (await db).rawQuery('SELECT COUNT(*) FROM clients')) ?? 0;

  Future<int> addClient(String name, String phone) async =>
      (await db).insert('clients', {'name': name, 'phone': phone});

  Future<void> deleteClient(int id) async {
    final d = await db;
    await d.transaction((t) async {
      final remote = await t.query('clients', columns: ['remote_id'], where: 'id = ?', whereArgs: [id]);
      final rid = remote.isEmpty ? null : remote.first['remote_id'] as int?;
      if (rid != null) await t.insert('pending_deletes', {'kind': 'client', 'remote_id': rid});
      await t.delete('entries', where: 'client_id = ?', whereArgs: [id]);
      await t.delete('clients', where: 'id = ?', whereArgs: [id]);
    });
  }

  Future<List<Entry>> entries(int clientId) async {
    final rows = await (await db).query('entries', where: 'client_id = ?', whereArgs: [clientId], orderBy: 'date DESC');
    return rows
        .map(
          (r) => Entry(
            id: r['id'] as int,
            clientId: r['client_id'] as int,
            amount: (r['amount'] as num).toDouble(),
            note: (r['note'] as String?) ?? '',
            date: DateTime.fromMillisecondsSinceEpoch(r['date'] as int),
            fromWhatsApp: r['source'] == 'WhatsApp',
          ),
        )
        .toList();
  }

  Future<void> addEntry(int clientId, double amount, String note) async => (await db).insert('entries', {
    'client_id': clientId,
    'amount': amount,
    'note': note,
    'date': DateTime.now().millisecondsSinceEpoch,
  });

  Future<void> deleteEntry(int id) async {
    final d = await db;
    await d.transaction((t) async {
      final remote = await t.query('entries', columns: ['remote_id'], where: 'id = ?', whereArgs: [id]);
      final rid = remote.isEmpty ? null : remote.first['remote_id'] as int?;
      if (rid != null) await t.insert('pending_deletes', {'kind': 'entry', 'remote_id': rid});
      await t.delete('entries', where: 'id = ?', whereArgs: [id]);
    });
  }

  // ---- Synchronisation

  Future<List<Client>> unsyncedClients() async {
    final rows = await (await db).query('clients', where: 'remote_id IS NULL');
    return rows.map((r) => Client(id: r['id'] as int, name: r['name'] as String, phone: r['phone'] as String)).toList();
  }

  Future<void> setClientRemoteId(int id, int remoteId) async =>
      (await db).update('clients', {'remote_id': remoteId}, where: 'id = ?', whereArgs: [id]);

  Future<List<PendingEntry>> unsyncedEntries() async {
    final rows = await (await db).rawQuery('''
      SELECT e.id, e.amount, e.note, c.remote_id AS client_remote_id
      FROM entries e JOIN clients c ON c.id = e.client_id
      WHERE e.remote_id IS NULL AND c.remote_id IS NOT NULL
    ''');
    return rows
        .map(
          (r) => PendingEntry(
            r['id'] as int,
            r['client_remote_id'] as int,
            (r['amount'] as num).toDouble(),
            (r['note'] as String?) ?? '',
          ),
        )
        .toList();
  }

  Future<void> setEntryRemoteId(int id, int remoteId) async =>
      (await db).update('entries', {'remote_id': remoteId}, where: 'id = ?', whereArgs: [id]);

  Future<List<(int id, String kind, int remoteId)>> pendingDeletes() async {
    final rows = await (await db).query('pending_deletes', orderBy: 'id');
    return rows.map((r) => (r['id'] as int, r['kind'] as String, r['remote_id'] as int)).toList();
  }

  Future<void> clearPendingDelete(int id) async =>
      (await db).delete('pending_deletes', where: 'id = ?', whereArgs: [id]);

  /// Applique un client reçu du serveur. Un client local de même nom, pas encore
  /// synchronisé, est rattaché plutôt que dupliqué.
  Future<void> applyRemoteClient(int remoteId, String name, String phone, bool deleted) async {
    final d = await db;
    final existing = await d.query('clients', where: 'remote_id = ?', whereArgs: [remoteId]);
    if (deleted) {
      if (existing.isNotEmpty) {
        final id = existing.first['id'] as int;
        await d.delete('entries', where: 'client_id = ?', whereArgs: [id]);
        await d.delete('clients', where: 'id = ?', whereArgs: [id]);
      }
      return;
    }
    if (existing.isNotEmpty) {
      await d.update('clients', {'name': name, 'phone': phone}, where: 'remote_id = ?', whereArgs: [remoteId]);
      return;
    }
    final sameName = await d.query('clients', where: 'remote_id IS NULL AND name = ?', whereArgs: [name], limit: 1);
    if (sameName.isNotEmpty) {
      await d.update('clients', {'remote_id': remoteId}, where: 'id = ?', whereArgs: [sameName.first['id']]);
    } else {
      await d.insert('clients', {'name': name, 'phone': phone, 'remote_id': remoteId});
    }
  }

  Future<void> applyRemoteEntry({
    required int remoteId,
    required int clientRemoteId,
    required double amount,
    required String note,
    required DateTime date,
    required String source,
    required bool deleted,
  }) async {
    final d = await db;
    if (deleted) {
      await d.delete('entries', where: 'remote_id = ?', whereArgs: [remoteId]);
      return;
    }
    final exists = await d.query('entries', columns: ['id'], where: 'remote_id = ?', whereArgs: [remoteId]);
    if (exists.isNotEmpty) return;
    final client = await d.query('clients', columns: ['id'], where: 'remote_id = ?', whereArgs: [clientRemoteId]);
    if (client.isEmpty) return;
    await d.insert('entries', {
      'client_id': client.first['id'],
      'amount': amount,
      'note': note,
      'date': date.millisecondsSinceEpoch,
      'remote_id': remoteId,
      'source': source,
    });
  }
}
