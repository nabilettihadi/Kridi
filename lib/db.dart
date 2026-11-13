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

  Entry({this.id, required this.clientId, required this.amount, this.note = '', required this.date});
}

class AppDb {
  AppDb._();
  static final AppDb instance = AppDb._();
  Database? _db;

  Future<Database> get db async {
    _db ??= await openDatabase(
      join(await getDatabasesPath(), 'kridi.db'),
      version: 1,
      onCreate: (d, _) async {
        await d.execute('CREATE TABLE clients(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, phone TEXT NOT NULL)');
        await d.execute('CREATE TABLE entries(id INTEGER PRIMARY KEY AUTOINCREMENT, client_id INTEGER NOT NULL, amount REAL NOT NULL, note TEXT, date INTEGER NOT NULL)');
        await d.execute('CREATE INDEX idx_entries_client ON entries(client_id)');
      },
    );
    return _db!;
  }

  Future<List<Client>> clients({String query = ''}) async {
    final rows = await (await db).rawQuery('''
      SELECT c.id, c.name, c.phone, COALESCE(SUM(e.amount), 0) AS balance
      FROM clients c LEFT JOIN entries e ON e.client_id = c.id
      WHERE c.name LIKE ? OR c.phone LIKE ?
      GROUP BY c.id ORDER BY balance DESC, c.name
    ''', ['%$query%', '%$query%']);
    return rows
        .map((r) => Client(
              id: r['id'] as int,
              name: r['name'] as String,
              phone: r['phone'] as String,
              balance: (r['balance'] as num).toDouble(),
            ))
        .toList();
  }

  Future<int> clientCount() async =>
      Sqflite.firstIntValue(await (await db).rawQuery('SELECT COUNT(*) FROM clients')) ?? 0;

  Future<int> addClient(String name, String phone) async =>
      (await db).insert('clients', {'name': name, 'phone': phone});

  Future<void> deleteClient(int id) async {
    final d = await db;
    await d.transaction((t) async {
      await t.delete('entries', where: 'client_id = ?', whereArgs: [id]);
      await t.delete('clients', where: 'id = ?', whereArgs: [id]);
    });
  }

  Future<List<Entry>> entries(int clientId) async {
    final rows = await (await db).query('entries', where: 'client_id = ?', whereArgs: [clientId], orderBy: 'date DESC');
    return rows
        .map((r) => Entry(
              id: r['id'] as int,
              clientId: r['client_id'] as int,
              amount: (r['amount'] as num).toDouble(),
              note: (r['note'] as String?) ?? '',
              date: DateTime.fromMillisecondsSinceEpoch(r['date'] as int),
            ))
        .toList();
  }

  Future<void> addEntry(int clientId, double amount, String note) async => (await db).insert('entries', {
        'client_id': clientId,
        'amount': amount,
        'note': note,
        'date': DateTime.now().millisecondsSinceEpoch,
      });

  Future<void> deleteEntry(int id) async => (await db).delete('entries', where: 'id = ?', whereArgs: [id]);
}
