# ABAC – Rollout-Übersicht über alle Services

Stand: 2026-12-08 (Abschnitt 1; Abschnitte 2, 4 und 6: 2026-12-02). Ziel: ABAC in möglichst allen Services auf `master` (staging) nutzen.
Grundlage: `origin/master` aller lokal geklonten `simplic-oxs-*`-Repos und die laufenden Deployments auf staging.

Die Spalte **Org-Repos** zählt die Dateien, die `MongoOrganizationRepositoryBase` erwähnen. Sie ist
ein Näherungswert für den Aufwand (ungefähr ein Datentyp bzw. eine Action pro Repository).
**Such-Index** heißt: Der Service liefert Daten an Search-v2. Diese Daten sind in der *Suche* schon
ABAC-gefiltert, die eigenen API-Endpunkte des Service aber nicht.

---

## 1. Stand heute

| Service | Status |
|---|---|
| **simplic-oxs** (Framework) | ✅ ABAC-Pakete veröffentlicht: Lesen, OxQL und Schreiben ab `Simplic.OxS.Server` `4.0.626.1208` und `Simplic.OxS.Data.MongoDB` `4.0.426.1208` |
| **simplic-oxs-identity** | ✅ Policy-API, Feld-Mappings, Compiler (Quelle der Wahrheit) |
| **simplic-oxs-search-v2** | ✅ filtert Suchtreffer aller Datentypen |
| **simplic-oxs-logistics-v2** | ✅ Lesen auf staging getestet. Schreibrechte fertig auf `feature/abac-oxql`, noch nicht gemergt |
| **simplic-oxs-contact** | ✅ Lesen auf staging getestet. Schreibrechte fertig auf `feature/abac`, noch nicht gemergt |
| **simplic-oxs-contract** | ✅ Lesen auf staging getestet. Schreibrechte fertig auf `feature/abac`, noch nicht gemergt |

Alle anderen Services nutzen ABAC noch nicht.

---

## 2. Vor dem breiten Rollout: Bausteine ins Framework verschieben

In logistics-v2 sind drei Bausteine entstanden, die **jeder** Service braucht. Ohne Verschiebung
würden sie in rund 40 Repos kopiert:

| Baustein (heute in logistics-v2) | Wohin | Warum |
|---|---|---|
| `LogisticsAbacReadFilterProvider` (nimmt Bus-Consumer, Jobs und Aufrufe mit internem Key aus) | `Simplic.OxS.Server`, Standard in `AddAbacRuntime` | Ohne ihn sperrt Zero Trust die Hintergrundverarbeitung |
| Konstante `InternalKeyAdmittedItem` (Kopie eines `internal`-Werts) | öffentlich im Framework | Doppelte Literale brechen still, wenn sich der Wert ändert |
| `LogisticsAbacPipeline` (ABAC-Filter für Aggregationen und `$lookup`) | `Simplic.OxS.Data.MongoDB` | Wird überall gebraucht, wo Repos Pipelines nutzen |
| Consumer für die Policy-Aktivierung (heute eine Subklasse pro Service) | automatisch in `AddAbacRuntime` registrieren | spart einen Pflichtschritt, der sonst leicht vergessen wird |

Danach wird pro Service ein **neues Framework-Release** fällig. Die Versionsangaben unten beziehen sich auf den Stand
vor dieser Verschiebung.

---

## 3. Was pro Service zu tun ist

1. Pakete `Simplic.OxS.Server` und `Simplic.OxS.Data.MongoDB` auf die ABAC-Version heben.
2. `Startup.cs`: `services.AddAbacRuntime(Configuration);`
3. `k8s/deployment-dev.yml` und `deployment-prod.yml`: `InternalHosts__identity: "simplic-oxs-identity"`.
4. Klasse `{Service}AbacActions` mit einer Action pro Datentyp: `oxs:{service}.{typ}:read`.
   **Gleiches Schema wie der Datentyp im Such-Index**, dann deckt eine Regel Suche und API ab.
5. Jedes Org-Repository: `AbacReadAction` überschreiben, `IAbacReadFilterProvider` an den Basiskonstruktor durchreichen.
6. Direkte Collection-Zugriffe (`Collection.Find`, `FindOneAndUpdate`, `Aggregate`, `AsQueryable`) mit
   `ApplyAbacReadFilterAsync` bzw. dem Pipeline-Helfer absichern.
7. Guard-Test (wie `RepositoryAbacReadActionTest`): Jedes Org-Repo hat eine Action.
8. Schreibrechte: jeder Controller bekommt `[AbacWrite(…)]` mit `oxs:{service}.{typ}:write`, Ausnahmen `[AbacNoWrite("Grund")]`.
   Direkte Schreibzugriffe auf die Collection mit `ApplyAbacWriteFilter` absichern. Guard-Test:
   `AbacWriteFilter.FindUnprotectedEndpoints` ist leer (Konzept §7.7).
9. Auf staging prüfen, z. B. mit Abschnitt 5 bis 7 der [Tester-Anleitung](ABAC-Tester-Anleitung.md) für den Service.

Das Risiko für Kunden ist gering: Organisationen **ohne Policy** behalten vollen Zugriff (`AllowAllWhenEmpty`).
Zero Trust greift erst, wenn eine Organisation eine Policy hat. Deren Policy muss dann den neuen Service mit erlauben.

---

## 4. Services nach Aufwand

### Gruppe A: Pakete schon auf v4, nur einbauen

| Service | Org-Repos | Server / MongoDB | Such-Index |
|---|---|---|---|
| contract | 8 | 4.0.226.1105 / 4.0.226.1105 | ✅ |
| pricing | 5 | 4.0.226.1105 / **3.0.625.1226** (MongoDB anheben) | – |

### Gruppe B: von v3 auf v4 (eine Major-Version)

| Service | Org-Repos | Server / MongoDB | Such-Index | Hinweis |
|---|---|---|---|---|
| hr | 41 | 3.1.1926.1028 / 3.0.625.1226 | ✅ | größter Umfang |
| vehicle-v2 | 21 | 3.1.1926.1028 / 3.0.625.1226 | ✅ | |
| telematic | 19 | **1.4.1225.905 und 3.0.4626.713** / 3.0.625.1226 | – | Projekte mit unterschiedlichen Versionen, vorher vereinheitlichen |
| erp | 17 | 3.1.1926.1028 / 3.0.625.1226 | ✅ | sehr aktiv |
| accounting | 14 | 3.0.2026.122 / 3.0.625.1226 | ✅ | |
| cleaning-v2 | 12 | 3.1.1426.818 / 3.0.625.1226 | – | |
| ai | 9 | 3.1.1426.818 / 3.0.325.1213 | ✅ | |
| storage-management | 8 | 3.0.2026.122 / 3.0.625.1226 | ✅ | |
| document-v2 | 7 | 3.0.1826.102 / 3.0.625.1226 | ✅ | |
| mail | 4 | 3.1.1426.818 / 3.0.625.1226 | – | |
| article | 3 | 3.0.2026.122 / 3.0.625.1226 | – | |
| construction-site | 3 | 3.0.2026.122 / 3.0.625.1226 | – | |
| vpc | 3 | 3.0.2026.122 / 3.0.625.1226 | – | |
| wiki | 3 | 3.1.426.809 / 3.0.625.1226 | ✅ | |
| sequence-number | 2 | 3.0.4626.713 / 3.0.625.1226 | – | eher Infrastruktur, niedrige Priorität |

### Gruppe C: von v1/v2 auf v4 (mehrere Major-Versionen, höherer Aufwand)

| Service | Org-Repos | Server / MongoDB | Such-Index | Hinweis |
|---|---|---|---|---|
| **contact** | 3 | 1.4.1925.1006 / 1.1.224.604 | ✅ | **hohe Priorität:** Kontakte sind schon per Policy geregelt, die direkte API aber nicht |
| logistics (v1) | 21 | 1.4.2025.1017 / 1.1.224.604 | ✅ | Wird v1 noch genutzt? Sonst überspringen |
| hr-v2 | 18 | 1.4.1425.908 / 1.1.224.604 | – | Verhältnis zu `hr` klären (siehe 5.) |
| datahub | 8 | 2.0.1225.1031 / 1.1.224.604 | – | |
| vehicle | 8 | 1.4.1425.908 / 1.1.224.604 | – | v1 neben vehicle-v2 |
| organization | 7 | 1.4.1425.908 / 1.1.224.604 | – | Achtung: Identity fragt organization intern ab, die Ausnahmen für interne Aufrufe müssen greifen |
| vehicle-temperature | 6 | 1.4.1425.908 / 1.1.224.604 | – | |
| flow | 5 | 1.4.1425.908 / 1.1.224.604 | – | |
| repository-v2 | 5 | 1.4.1425.908 / 1.1.224.604 | – | |
| insight-collector | 5 | 1.4.1425.908 / 1.1.224.604 | – | |
| document | 4 | 1.4.1425.908 / 1.1.224.604 | ✅ | v1 neben document-v2 |
| sensor | 4 | 1.4.1425.908 / 1.1.224.604 | – | |
| workshop | 4 | 1.4.1225.905 / 1.1.224.604 | – | v1 neben workshop-v2 |
| survey | 3 | 1.4.1425.908 / 1.1.224.604 | ✅ | |
| taskboard | 3 | 1.4.1425.908 / 1.1.224.604 | – | |
| resource-locking | 2 | 1.4.1225.905 / 1.1.224.604 | – | eher Infrastruktur |
| timeslot | 2 | 1.0.5422.803 / 1.0.3122.728 | – | sehr alte Pakete |
| billing | 1 | 3.0.2026.122 / 1.1.224.604 | – | |
| dtco | 1 | 3.0.2026.122 / 1.1.224.604 | – | |
| notification | 1 | 1.4.1425.908 / 1.1.224.604 | – | |
| logistics-broker | 1 | 1.4.1425.908 / 1.1.224.604 | – | |
| insight | 1 | 1.0.8322.1213 / 1.0.3522.1219 | – | sehr alte Pakete |

### Gruppe D: kein ABAC nötig (keine Org-Daten oder reine Infrastruktur)

auth, cdn, document-processing, geo, member, profile, identity (bereits Policy-Quelle),
search v1 (wird abgeschaltet), agent-skill, internal-client, k8s-platform, hosting-templates.

### Nicht auf staging deployt (vermutlich Altbestand, überspringen)

cleaning (v1), devops, ox, repository (v1), sflx, microservice-template, simplic-oxs-2.

---

## 5. Nicht geprüft / zu klären

**Auf staging deployt, aber nicht lokal geklont** (Stand unbekannt):
change-tracking, contact-v2, crm, damage-management, data-analytics, logistics-analytics, messaging,
ox-v2, provider-rossum, service-registry, workshop-v2. Dazu kommt reporting: Die lokale Kopie ist kein Git-Repo,
sie nutzt Server 1.0.22.529 und hat 1 Org-Repository.

**v1 und v2 laufen parallel:** contact / contact-v2, document / document-v2, hr / hr-v2,
logistics / logistics-v2, vehicle / vehicle-v2, workshop / workshop-v2. Pro Paar klären, welcher
Service fachlich noch genutzt wird. Nur der aktive braucht ABAC.

---

## 6. Vorgeschlagene Reihenfolge

1. **Framework:** die Bausteine aus Abschnitt 2 übernehmen und releasen. Optional gleich auch Schreibrechte (`:write`) einbauen,
   damit nicht jeder Service zweimal angefasst wird.
2. **Pilot mit wenig Aufwand:** contract (Pakete schon v4, 8 Repos), um die Framework-Bausteine an einem zweiten Service zu bestätigen.
3. **Kerndaten mit Suche:** contact, erp, hr, vehicle-v2, document-v2, accounting, storage-management.
4. Übrige Services aus Gruppe B.
5. Gruppe C, sobald geklärt ist, welche v1-Services noch gebraucht werden.

---

## Anhang: Release auf production

Für production müssen identity, search-v2 und logistics-v2 von `master` nach `production` (in dieser Reihenfolge:
identity zuerst). Auf production gibt es noch keine Policies, alle Organisationen behalten also vollen Zugriff.
Vor dem Release prüfen: `Auth__InternalApiKey` ist in allen drei Pipelines identisch.
