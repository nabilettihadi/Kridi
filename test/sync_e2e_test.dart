// Test de bout en bout avec un vrai serveur Kridi (dossier server/).
// Ignoré sauf si KRIDI_SERVER_URL et KRIDI_TOKEN sont définis ; le serveur doit
// déjà contenir un client « Mohamed » qui doit 50 DH (voir server/README.md).
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:kridi/db.dart';
import 'package:kridi/sync.dart';
import 'package:path/path.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:sqflite_common_ffi/sqflite_ffi.dart';

void main() {
  final url = Platform.environment['KRIDI_SERVER_URL'];
  final token = Platform.environment['KRIDI_TOKEN'];
  final skip = url == null || token == null ? 'KRIDI_SERVER_URL / KRIDI_TOKEN non définis' : null;

  Future<List<dynamic>> serverCustomers() async => jsonDecode(
        (await http.get(Uri.parse('$url/api/customers'), headers: {'Authorization': 'Bearer $token'})).body,
      ) as List<dynamic>;

  test('synchronisation avec le serveur', () async {
    sqfliteFfiInit();
    databaseFactory = databaseFactoryFfi;
    final path = join(await getDatabasesPath(), 'kridi.db');
    if (File(path).existsSync()) File(path).deleteSync();
    SharedPreferences.setMockInitialValues({});
    final db = AppDb.instance;
    final sync = SyncService.instance;

    // Liaison + première synchronisation : les opérations WhatsApp arrivent.
    expect(await sync.link(url!, 'mauvais-jeton'), SyncResult.unauthorized);
    expect(await sync.link(url, token!), SyncResult.ok);
    var clients = await db.clients();
    final mohamed = clients.singleWhere((c) => c.name == 'Mohamed');
    expect(mohamed.balance, 50);
    final entries = await db.entries(mohamed.id!);
    expect(entries.single.fromWhatsApp, isTrue);

    // Saisie locale envoyée au serveur.
    final aicha = await db.addClient('Aicha', '0661000000');
    await db.addEntry(aicha, 30, 'khobz');
    expect(await sync.sync(), SyncResult.ok);
    expect((await serverCustomers()).singleWhere((c) => c['name'] == 'Aicha')['balance'], 30);

    // Une deuxième synchronisation ne crée pas de doublon.
    expect(await sync.sync(), SyncResult.ok);
    clients = await db.clients();
    expect(clients.where((c) => c.name == 'Aicha').length, 1);
    expect((await db.entries(aicha)).length, 1);

    // Suppression locale propagée.
    await db.deleteEntry((await db.entries(aicha)).single.id!);
    expect(await sync.sync(), SyncResult.ok);
    expect((await serverCustomers()).singleWhere((c) => c['name'] == 'Aicha')['balance'], 0);
  }, skip: skip);
}
