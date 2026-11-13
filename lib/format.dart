import 'package:intl/intl.dart';

final _money = NumberFormat('#,##0.##', 'en');
String dh(double v) => '${_money.format(v)} درهم';
String dateFr(DateTime d) => DateFormat('dd/MM/yyyy HH:mm').format(d);

/// Ra9m maghribi -> format international l WhatsApp (06xxxxxxxx -> 2126xxxxxxxx)
String waPhone(String phone) {
  var p = phone.replaceAll(RegExp(r'[^0-9]'), '');
  if (p.startsWith('00')) p = p.substring(2);
  if (p.startsWith('0')) p = '212${p.substring(1)}';
  return p;
}
