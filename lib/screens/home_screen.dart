import 'package:flutter/material.dart';

import '../db.dart';
import '../format.dart';
import '../premium.dart';
import '../sync.dart';
import 'client_screen.dart';
import 'whatsapp_screen.dart';

class HomeScreen extends StatefulWidget {
  const HomeScreen({super.key});

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  List<Client> _clients = [];
  String _query = '';

  @override
  void initState() {
    super.initState();
    AppDb.instance.changes.addListener(_load);
    _load();
    SyncService.instance.syncQuietly();
  }

  @override
  void dispose() {
    AppDb.instance.changes.removeListener(_load);
    super.dispose();
  }

  Future<void> _load() async {
    final list = await AppDb.instance.clients(query: _query);
    if (mounted) setState(() => _clients = list);
  }

  double get _total => _clients.fold(0, (s, c) => s + (c.balance > 0 ? c.balance : 0));

  Future<void> _addClient() async {
    final count = await AppDb.instance.clientCount();
    final allowed = await Premium.canAddClient(count);
    if (!mounted) return;
    if (!allowed) {
      await showPremiumDialog(context);
      return;
    }
    if (!mounted) return;
    final name = TextEditingController();
    final phone = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('زبون جديد'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: name,
              decoration: const InputDecoration(labelText: 'السمية'),
            ),
            TextField(
              controller: phone,
              keyboardType: TextInputType.phone,
              decoration: const InputDecoration(labelText: 'رقم التيليفون (06...)'),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('إلغاء')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('زيد')),
        ],
      ),
    );
    if (ok == true && name.text.trim().isNotEmpty) {
      await AppDb.instance.addClient(name.text.trim(), phone.text.trim());
      _load();
      SyncService.instance.syncQuietly();
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Scaffold(
      appBar: AppBar(
        title: const Text('كريدي — كناش الكريدي'),
        actions: [
          IconButton(
            tooltip: 'كريدي ف واتساب',
            icon: const Icon(Icons.mic),
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const WhatsAppScreen())),
          ),
          IconButton(
            tooltip: 'بريميوم',
            icon: const Icon(Icons.workspace_premium),
            onPressed: () => showPremiumDialog(context),
          ),
        ],
      ),
      body: Column(
        children: [
          Container(
            width: double.infinity,
            margin: const EdgeInsets.all(16),
            padding: const EdgeInsets.all(20),
            decoration: BoxDecoration(color: scheme.primaryContainer, borderRadius: BorderRadius.circular(16)),
            child: Column(
              children: [
                const Text('مجموع الكريدي عند الناس'),
                const SizedBox(height: 6),
                Text(
                  dh(_total),
                  style: Theme.of(context).textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.bold),
                ),
              ],
            ),
          ),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: TextField(
              decoration: const InputDecoration(
                prefixIcon: Icon(Icons.search),
                hintText: 'قلب على زبون',
                border: OutlineInputBorder(),
              ),
              onChanged: (v) {
                _query = v;
                _load();
              },
            ),
          ),
          Expanded(
            child: _clients.isEmpty
                ? const Center(child: Text('ما كاين حتى زبون. زيد واحد ب +'))
                : RefreshIndicator(
                    onRefresh: () async {
                      await SyncService.instance.sync();
                      await _load();
                    },
                    child: ListView.separated(
                      physics: const AlwaysScrollableScrollPhysics(),
                      itemCount: _clients.length,
                      separatorBuilder: (_, _) => const Divider(height: 1),
                      itemBuilder: (_, i) {
                        final c = _clients[i];
                        return ListTile(
                          leading: CircleAvatar(child: Text(c.name.characters.first)),
                          title: Text(c.name),
                          subtitle: Text(c.phone),
                          trailing: Text(
                            dh(c.balance),
                            style: TextStyle(
                              fontWeight: FontWeight.bold,
                              color: c.balance > 0 ? Colors.red.shade700 : Colors.green.shade700,
                            ),
                          ),
                          onTap: () async {
                            await Navigator.push(context, MaterialPageRoute(builder: (_) => ClientScreen(client: c)));
                            _load();
                          },
                        );
                      },
                    ),
                  ),
          ),
        ],
      ),
      floatingActionButton: FloatingActionButton.extended(
        onPressed: _addClient,
        icon: const Icon(Icons.person_add),
        label: const Text('زبون'),
      ),
    );
  }
}
