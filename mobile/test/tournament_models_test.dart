import 'package:flutter_test/flutter_test.dart';
import 'package:gamehall_torneios/core/format.dart';
import 'package:gamehall_torneios/features/tournaments/tournament_models.dart';

Map<String, dynamic> summaryJson({
  int teams = 5,
  int maxTeams = 16,
  int? confirmed,
  int reserved = 0, // reservadas a pagar, além das confirmadas
  String status = 'registration_open',
}) => {
      'id': 'a1',
      'name': 'Taça Teste',
      'organizerName': 'Clube Demo',
      'sport': 'football7',
      'format': 'single_elimination',
      'status': status,
      'startsOn': '2026-11-05',
      'endsOn': '2026-11-06',
      'locationName': 'Pavilhão X',
      'entryFeeCents': 6000,
      'teamsRegistered': teams,
      'teamsConfirmed': confirmed ?? 0,
      'isFull': (confirmed ?? 0) + reserved >= maxTeams,
      'isSoldOut': (confirmed ?? 0) >= maxTeams,
      'maxTeams': maxTeams,
      'minAge': 18,
      'maxAge': null,
      'ageLabel': '18+',
      'registrationClosesAt': '2026-10-30T23:00:00Z',
    };

void main() {
  test('TournamentPage.fromJson lê a lista paginada', () {
    final page = TournamentPage.fromJson({
      'items': [summaryJson()],
      'total': 1,
      'page': 1,
      'pageSize': 20,
    });
    expect(page.items.single.name, 'Taça Teste');
    expect(page.items.single.maxAge, isNull);
    expect(page.items.single.startsOn, DateTime(2026, 11, 5));
    expect(page.total, 1);
  });

  test('lê a data de abertura das inscrições (pode faltar)', () {
    expect(TournamentSummary.fromJson(summaryJson()).registrationOpensAt, isNull);
    final s = TournamentSummary.fromJson({...summaryJson(), 'registrationOpensAt': '2026-10-01T09:00:00Z'});
    expect(s.registrationOpensAt, DateTime.utc(2026, 10, 1, 9).toLocal());
  });

  test('«Inscrições em breve» só enquanto as inscrições não abriram e o torneio não está suspenso', () {
    final now = DateTime.utc(2026, 9, 1, 12);
    final soon = TournamentSummary.fromJson({...summaryJson(), 'registrationOpensAt': '2026-10-01T09:00:00Z'});
    expect(soon.isRegistrationSoon(now), isTrue);
    expect(soon.displayStatus(now), 'registration_soon');
    expect(TournamentLabels.statusOf(soon.displayStatus(now)), 'Inscrições em breve');

    // Já abriram: continua «Inscrições abertas».
    final opened = TournamentSummary.fromJson({...summaryJson(), 'registrationOpensAt': '2026-08-01T09:00:00Z'});
    expect(opened.displayStatus(now), opened.status);
    // Sem data de abertura: abertas desde a publicação.
    expect(TournamentSummary.fromJson(summaryJson()).isRegistrationSoon(now), isFalse);
    // Suspenso: o estado «suspended» sobrepõe-se (não é «em breve»).
    final suspended = TournamentSummary.fromJson({...summaryJson(), 'registrationOpensAt': '2026-10-01T09:00:00Z', 'suspended': true});
    expect(suspended.isRegistrationSoon(now), isFalse);
  });

  test('vagas restantes nunca ficam negativas', () {
    final s = TournamentSummary.fromJson(summaryJson(teams: 9, maxTeams: 8, confirmed: 9));
    expect(s.spotsLeft, 0);
  });

  test('só as equipas confirmadas ocupam vaga; as outras estão em formação', () {
    final s = TournamentSummary.fromJson(summaryJson(teams: 30, maxTeams: 8, confirmed: 3));
    expect(s.spotsLeft, 5);
    expect(s.teamsInFormation, 27);
    expect(s.isFull, isFalse);
    expect(s.showFullFlag, isFalse);
    expect(TournamentLabels.teamsLine(s.teamsConfirmed, s.maxTeams, s.teamsInFormation),
        '3/8 equipas confirmadas · 27 em formação');
    expect(TournamentLabels.teamsLine(8, 8, 0), '8/8 equipas confirmadas');
  });

  test('Reservado: todas reservadas ou confirmadas, mas nem todas confirmadas', () {
    final r = TournamentSummary.fromJson(summaryJson(teams: 12, maxTeams: 8, confirmed: 5, reserved: 3));
    expect(r.isFull, isTrue);
    expect(r.isSoldOut, isFalse);
    expect(r.showFullFlag, isTrue);
    expect(r.showSoldOut, isFalse);
  });

  test('etiqueta "Lotado" só nos torneios com inscrições abertas e vagas esgotadas', () {
    final full = TournamentSummary.fromJson(summaryJson(teams: 12, maxTeams: 8, confirmed: 8));
    expect(full.isFull, isTrue);
    expect(full.showFullFlag, isTrue);
    expect(full.showSoldOut, isTrue);
    final ongoing =
        TournamentSummary.fromJson(summaryJson(teams: 8, maxTeams: 8, confirmed: 8, status: 'ongoing'));
    expect(ongoing.isFull, isTrue);
    expect(ongoing.showFullFlag, isFalse);
  });

  test('isFull usa o valor do servidor e, sem ele, calcula pelas confirmadas', () {
    final json = summaryJson(teams: 8, maxTeams: 8, confirmed: 8)..remove('isFull');
    expect(TournamentSummary.fromJson(json).isFull, isTrue);
  });

  test('TournamentDetail.fromJson lê equipas e elegibilidade', () {
    final d = TournamentDetail.fromJson({
      'summary': summaryJson(),
      'description': 'x',
      'hasThirdPlace': true,
      'tiebreakers': ['points', 'draw'],
      'locationAddress': 'Rua 1',
      'minPlayersPerTeam': 9,
      'maxPlayersPerTeam': 14,
      'teams': [
        {'id': 't1', 'name': 'Águias', 'colorHex': '#E53935', 'confirmed': true},
        {'id': 't2', 'name': 'Bravos', 'colorHex': '#1E88E5', 'confirmed': false},
      ],
      'eligibility': {'canCreateTeam': false, 'reason': 'age_too_young'},
      'myTeamId': 't1',
      'myTeam': {'id': 't1', 'name': 'Águias', 'colorHex': '#E53935', 'isHost': true, 'membersCount': 5, 'confirmed': true},
      'otherVenues': [
        {'name': 'Pavilhão B', 'address': 'Rua 2'},
        {'name': 'Campo C', 'address': ''},
      ],
    });
    expect(d.otherVenues, ['Pavilhão B — Rua 2', 'Campo C']);
    expect(d.myTeam?.name, 'Águias');
    expect(d.myTeam?.membersCount, 5);
    expect(d.myTeam?.isHost, isTrue);
    expect(d.myTeam?.confirmed, isTrue);
    expect(d.myTeam?.color.toARGB32(), 0xFFE53935);
    expect(d.myTeamId, 't1');
    expect(d.hasThirdPlace, isTrue);
    expect(d.tiebreakers, ['points', 'draw']);
    expect(d.teams.first.color.toARGB32(), 0xFFE53935);
    expect(d.teams.map((t) => t.confirmed).toList(), [true, false]);
    expect(d.canCreateTeam, isFalse);
    expect(d.ineligibleReason, 'age_too_young');
  });

  test('TournamentDetail sem equipa não tem myTeam', () {
    final d = TournamentDetail.fromJson({
      'summary': summaryJson(),
      'teams': [],
      'eligibility': {'canCreateTeam': true},
      'myTeamId': null,
      'myTeam': null,
    });
    expect(d.myTeam, isNull);
    expect(d.otherVenues, isEmpty);
    expect(d.myTeamId, isNull);
  });

  test('textos em português', () {
    expect(TournamentLabels.sport('futsal'), 'Futsal');
    expect(TournamentLabels.status('registration_open'), 'Inscrições abertas');
    expect(TournamentLabels.tiebreaker('head_to_head'), 'Confronto direto');
    expect(TournamentLabels.tiebreaker('away_goals_for'), 'Golos marcados fora de casa');
    expect(TournamentLabels.tiebreaker('opponents'), 'Desempenho dos adversários enfrentados');
    expect(TournamentLabels.ineligible('age_too_young', minAge: 18),
        contains('18 anos'));
  });

  test('formatação de valores e datas', () {
    expect(Fmt.money(0), 'Grátis');
    expect(Fmt.money(6000), '60 €');
    expect(Fmt.money(3550), '35,50 €');
    expect(Fmt.date(DateTime(2026, 11, 5)), '5 nov 2026');
    expect(Fmt.dateRange(DateTime(2026, 11, 5), DateTime(2026, 11, 5)), '5 nov 2026');
    expect(Fmt.dateRange(DateTime(2026, 11, 5), DateTime(2026, 11, 7)), '5 nov – 7 nov 2026');
    expect(Fmt.parseDate('2026-11-05T10:00:00Z'), DateTime(2026, 11, 5));
  });

  group('torneio suspenso (12c-2)', () {
    test('lê suspended e o motivo; sem o campo (servidor antigo) não está suspenso', () {
      final old = TournamentSummary.fromJson(summaryJson());
      expect(old.suspended, isFalse);
      expect(old.suspensionReason, isNull);

      final j = summaryJson(confirmed: 16, reserved: 0)
        ..['suspended'] = true
        ..['suspensionReason'] = 'Pavilhão fechado';
      final t = TournamentSummary.fromJson(j);
      expect(t.suspended, isTrue);
      expect(t.suspensionReason, 'Pavilhão fechado');
      expect(t.showFullFlag, isFalse); // lotado não se mostra num torneio suspenso
    });

    test('etiqueta «Suspenso» sobrepõe-se ao estado e há mensagem para o motivo', () {
      expect(TournamentLabels.statusOf('registration_open', suspended: true), 'Suspenso');
      expect(TournamentLabels.statusOf('ongoing'), 'A decorrer');
      expect(TournamentLabels.statusOf('cancelled'), 'Cancelado');
      expect(TournamentLabels.ineligible('tournament_suspended', minAge: 18), contains('suspenso'));
    });
  });

  test('capa (13c-2): lê hasCover; sem o campo (servidor antigo) não há capa', () {
    expect(TournamentSummary.fromJson(summaryJson()).hasCover, isFalse);
    expect(TournamentSummary.fromJson(summaryJson()..['hasCover'] = true).hasCover, isTrue);
    expect(TournamentSummary.fromJson(summaryJson()).coverKey, isNull);
    expect(TournamentSummary.fromJson(summaryJson()..['coverKey'] = 'k1').coverKey, 'k1');
  });

  test('sem limite de equipas (13c-2b): maxTeams 0 não mostra "x/0" nem lota; lê minTeams', () {
    final json = summaryJson();
    json['maxTeams'] = 0;
    json['minTeams'] = 6;
    json['teamsConfirmed'] = 9;
    json.remove('isFull');
    final s = TournamentSummary.fromJson(json);
    expect(s.unlimitedTeams, isTrue);
    expect(s.minTeams, 6);
    expect(s.spotsLeft, greaterThan(1000));
    expect(TournamentLabels.teamsLine(9, 0, 2), '9 equipas confirmadas · 2 em formação');
    expect(TournamentSummary.fromJson(summaryJson()).minTeams, 2);
  });
}
