import '../../core/api_client.dart';
import 'notification_models.dart';

/// Chamadas à API da central de notificações.
class NotificationsRepository {
  NotificationsRepository(this._api);

  final ApiClient _api;

  Future<NotificationList> list() async {
    final res = (await _api.get('/api/v1/notifications', auth: true)).ensureOk();
    return NotificationList.fromJson(res.json);
  }

  Future<int> unreadCount() async {
    final res = (await _api.get('/api/v1/notifications/unread-count', auth: true)).ensureOk();
    return (res.json['count'] as num?)?.toInt() ?? 0;
  }

  /// Apaga uma notificação da central.
  Future<void> delete(String id) async {
    (await _api.delete('/api/v1/notifications/$id', auth: true)).ensureOk();
  }

  /// O líder responde à mudança de datas: [keepGoing] = a equipa continua; senão sai e fica com o reembolso total.
  Future<void> answerDatesConfirmation(String id, {required bool keepGoing}) async {
    (await _api.post('/api/v1/date-confirmations/$id/answer', body: {'continue': keepGoing}, auth: true)).ensureOk();
  }

  /// "Limpar tudo".
  Future<void> deleteAll() async {
    (await _api.delete('/api/v1/notifications', auth: true)).ensureOk();
  }

  Future<void> markAllRead() async {
    (await _api.post('/api/v1/notifications/read-all', auth: true)).ensureOk();
  }
}
