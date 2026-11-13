import 'package:flutter_test/flutter_test.dart';
import 'package:kridi/format.dart';

void main() {
  test('waPhone converts Moroccan numbers', () {
    expect(waPhone('06 12 34 56 78'), '212612345678');
    expect(waPhone('+212612345678'), '212612345678');
    expect(waPhone('00212612345678'), '212612345678');
  });
}
