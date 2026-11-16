import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';

import '../db.dart';
import '../format.dart';
import '../sync.dart';

class ClientScreen extends StatefulWidget {
  final Client client;
  const ClientScreen({super.key, required this.client});

  @override
  State<ClientScreen> createState() => _ClientScreenState();
}

class _ClientScreenState extends State<ClientScreen> {
  List<Entry> _entries = [];

  double get _balance => _entries.fold(0, (s, e) => s + e.amount);

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final list = await AppDb.instance.entries(widget.client.id!);
    if (mounted) setState(() => _entries = list);
  }

  Future<void> _add({required bool credit}) async {
    final amount = TextEditingController();
    final note = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(credit ? 'خدا بالكريدي' : 'خلص'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: amount,
              autofocus: true,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              decoration: const InputDecoration(labelText: 'المبلغ (درهم)'),
            ),
            TextField(
              controller: note,
              decoration: const InputDecoration(labelText: 'ملاحظة (اختياري)'),
            ),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('إلغاء')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('سجل')),
        ],
      ),
    );
    final v = double.tryParse(amount.text.replaceAll(',', '.'));
    if (ok == true && v != null && v > 0) {
      await AppDb.instance.addEntry(widget.client.id!, credit ? v : -v, note.text.trim());
      _load();
      SyncService.instance.syncQuietly();
    }
  }

  Future<void> _remind() async {
    final msg = 'السلام عليكم ${widget.client.name}، تذكير: باقي عليك ${dh(_balance)} فالحانوت. الله يخليك.';
    final uri = Uri.parse('https://wa.me/${waPhone(widget.client.phone)}?text=${Uri.encodeComponent(msg)}');
    if (!await launchUrl(uri, mode: LaunchMode.externalApplication) && mounted) {
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('ما قدرناش نحلو واتساب')));
    }
  }

  Future<void> _deleteClient() async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('مسح الزبون؟'),
        content: const Text('غادي يتمسح الزبون وكاع الحسابات ديالو.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('لا')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('مسح')),
        ],
      ),
    );
    if (ok == true) {
      await AppDb.instance.deleteClient(widget.client.id!);
      SyncService.instance.syncQuietly();
      if (mounted) Navigator.pop(context);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Scaffold(
      appBar: AppBar(
        title: Text(widget.client.name),
        actions: [IconButton(icon: const Icon(Icons.delete_outline), onPressed: _deleteClient)],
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
                const Text('باقي عليه'),
                Text(
                  dh(_balance),
                  style: Theme.of(context).textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.bold),
                ),
                const SizedBox(height: 12),
                if (_balance > 0 && widget.client.phone.isNotEmpty)
                  OutlinedButton.icon(
                    onPressed: _remind,
                    icon: const Icon(Icons.chat),
                    label: const Text('صيفط تذكير فواتساب'),
                  ),
              ],
            ),
          ),
          Expanded(
            child: ListView.builder(
              itemCount: _entries.length,
              itemBuilder: (_, i) {
                final e = _entries[i];
                final credit = e.amount > 0;
                return ListTile(
                  leading: Icon(
                    credit ? Icons.arrow_upward : Icons.arrow_downward,
                    color: credit ? Colors.red.shade700 : Colors.green.shade700,
                  ),
                  title: Text(credit ? 'كريدي: ${dh(e.amount)}' : 'خلص: ${dh(-e.amount)}'),
                  subtitle: Text(
                    [dateFr(e.date), if (e.note.isNotEmpty) e.note, if (e.fromWhatsApp) 'واتساب'].join(' • '),
                  ),
                  onLongPress: () async {
                    await AppDb.instance.deleteEntry(e.id!);
                    _load();
                    SyncService.instance.syncQuietly();
                  },
                );
              },
            ),
          ),
        ],
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(
            children: [
              Expanded(
                child: FilledButton.icon(
                  style: FilledButton.styleFrom(
                    backgroundColor: Colors.red.shade700,
                    padding: const EdgeInsets.all(16),
                  ),
                  onPressed: () => _add(credit: true),
                  icon: const Icon(Icons.add),
                  label: const Text('كريدي'),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: FilledButton.icon(
                  style: FilledButton.styleFrom(
                    backgroundColor: Colors.green.shade700,
                    padding: const EdgeInsets.all(16),
                  ),
                  onPressed: () => _add(credit: false),
                  icon: const Icon(Icons.payments),
                  label: const Text('خلص'),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
