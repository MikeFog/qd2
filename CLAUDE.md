# qd2 Claude Code instructions

This is a legacy Windows Forms advertising agency system.

Primary stack:
- C# / .NET Framework / Windows Forms
- MS SQL Server
- Stored procedure centric architecture
- Main application project: Client
- Shared framework: FogSoft.WinForm
- SQL project: ArtvisDB

Before making non-trivial changes:
1. Read `docs/ARCHITECTURE.md`.
2. Read `docs/AI_AGENT_PLAYBOOK.md`.
3. Find existing similar implementation before editing.
4. Identify all affected layers: WinForms UI, business classes, DAL, SQL stored procedures, logging.
5. Produce a short plan before code changes.
6. Keep changes minimal and targeted.
7. Do not introduce new frameworks or large refactoring unless explicitly requested.
8. Do not change stored procedure contracts without checking all C# and metadata-driven callers.
9. For SQL changes, search both C# callers and metadata mappings.
10. For UI grid changes, check event re-entrancy, rebinding, selection/check-all behavior and performance.
11. For payment/campaign logic, check transaction boundaries and recalculation side effects.
12. Before final answer, provide a concise validation checklist.
13. Task process, independent review before commit (`qd2-reviewer`) and how to record knowledge: `docs/AI_AGENT_PLAYBOOK.md`, section «Процесс задачи и ревью».

Important project documents:
- Architecture map: `docs/ARCHITECTURE.md`
- AI workflow/playbook: `docs/AI_AGENT_PLAYBOOK.md`
- Improvement candidates (non-bugs, future work): `docs/IMPROVEMENTS.md`
- Business-rule errors (`RAISERROR('Ключ')` + таблица `iMessage`, как добавить правило): `docs/business-errors.md`
- UI rules for user messages (titles, buttons, texts; desktop and web): `docs/UI_RULES.md` — read before adding or changing any message box / info dialog / menu item name; also lists known deviations.
- Logging guide: `docs/LOGGING.md`
- SmartGrid control reference: `docs/smartgrid.md`
- Tariff grid family reference: `docs/tariffgrid.md` — all placement/window grids (`TariffGrid` hierarchy, `TariffWithRangeGrid`, `ComboModuleGrid`, `TrafficGrid`): hosts, procedures, cell semantics, prod timings, ranked performance defects П-1…П-17. Read before touching any grid, placement form or template generator. Web design: `docs/tasks/web-tariffgrid.md`.
- Window merging reference: `docs/window-merging.md` — two distinct "склейка" mechanisms: `TariffUnion` (pricelist-level tariff continuation) and `TariffWindow.windowPrevId`/`windowNextId` (per-day window chains); entry points, readers, and known defects.
- Original vs actual reference: `docs/window-original-actual.md` — rule since 07.10.2026 (Deploy/24–35): everything (air, grids, checks, rights, money, journals, reports) reads the actual window `Issue.actualWindowID` + `TariffWindow.windowDateActual`; original values stay only as tariff-slot key, module/pack day and transfer history. Two independent pairs: window time (`windowDateOriginal`/`windowDateActual`, `TariffWindowMoveTime`) and issue window (`originalWindowID`/`actualWindowID`, only `IssueTransfer` splits them); readers, lifecycle of the pair, columns still carrying the actual window under old names (stage 9), remaining gaps and defects. Read before touching any reader/writer of issue time or window occupancy.
- `broadcastStart` reference: `docs/broadcast-start.md` — legacy "broadcast day start" field in `Pricelist`/`SponsorProgramPricelist`; full inventory of 49 dependent DB objects and 11 C# files (several shared with web via FogSoft.Core) grouped by removal cost, data-state evidence that the field is dormant, and a staged removal plan. Read before touching anything that shifts `issueDate` by `broadcastStart`.
- Media plan («График размещения») reference: `docs/mediaplan.md` — all 21 print actions + menu/ActionForm entry points, two sheet layouts (by campaign / by agency-station), block layout, SQL (`MediaPlanRetrieve_v2`), settings, pitfalls, real usage from logs. Web port plan: `docs/tasks/web-mediaplan.md`.
- Media plan import (Excel → draft action, desktop and web): `docs/tasks/web-mediaplan-import.md` — file parser `MediaPlanFile`, matching/window choice/write `MediaPlanImport` (shared via `Client/Classes`), rules for exact time vs interval, named placeholder rollers (`GetMuteRoller @rollerName`), Deploy/130 (26.12.2026, not on prod). It reads the sheet by its labels, so read it before changing labels or layout in `MediaPlanBuilder`.
- Mass operations on selected tariff-grid windows: `docs/mass-window-operations.md` — Del / Insert / Ctrl+R (roller replace) / roller checklist in linear `CampaignForm` and veer `EditIssuesForm`; where enabled, implementation differences, why linear replace goes per issue.
- Action/campaign forms reference: `docs/action-forms.md` — how actions and campaigns are created and edited in the desktop (`ActionForm`, the `CampaignForm` "superform" in five modes, veer `EditIssuesForm`, combo `ComboModulePlacementForm`, three creation paths), feature matrices, usage stats, defects Д-1…Д-45. Web plan (action page with placement tabs by kind of place, one creation wizard): `docs/tasks/web-action-forms.md`; since stage 6 its «Модули» tab (`ModuleDaySource`, `ActionModulesTab`) replaces module mode М and combo; stage 7 «Спонсорство» — questions В-27…В-37 decided 22.10.2026, sub-stage 7.0 done 22.10.2026 (core `ProgramSource`, bonus rollers in `WindowsSource`/`TemplateSource` with recalculation after every step, Deploy/68 `ProgramIssueIUD`); 7.1 done 22.10.2026 (tab «Спонсорство» = `ActionWindowsTab` with `Sponsorship`: program strip view-only, bonus rollers already editable; entries 151/481, wizard, В-37); 7.2 done 22.10.2026 (click on a program with «Предмет рекламы» field, «Отменить» for programs — `PlacementUndo.Kind.Programs`); 7.3–7.4 done 22.10.2026 (live check of templates/transfer for bonus rollers; deletion of program issues 86/89 with recalculation after every step, Deploy/69 `CampaignDaysTreePassport` branch 100); 7.5 done 22.10.2026 (Spanish strings, Deploy/70; final review — own program issues of a deleted action shown in the strip) — stage 7 complete, Deploy/68–70 not on prod; stage 8 «Пакеты» — analysis and questions В-38…В-46 (23.10.2026), defects Д-34…Д-45, Deploy/74 proposed.
- Roller types (`iRollerActionType`) inventory: `docs/roller-types.md` — all 11 types × placement rules, grid/fill statistics, DJin export order, auto-framing of agitation, findings Н-1…Н-12 and a checklist for adding a new type. Customer summary: `docs/roller-types-customer.md`. Read before adding or changing a roller type.
- Price calculator (`miPriceCalculator`, `PriceCalculatorForm`/`PriceCalculatorGrid`): `docs/tasks/web-price-calculator.md` — desktop functions, formula T×c×m×k vs the real campaign price (coefficient rule of the placer, rounding at volume-discount thresholds), usage, defects К-1…К-35, web plan and stages К.0…К.6 (К.0 — desktop fixes and Deploy/53, К.1 — core engine `PriceCalculatorEngine`/`PriceCalculatorData` and Deploy/54, done 17.10.2026; К.2 — web «Расчёты» `/price-calculator` with `PriceCalculatorSession` and Deploy/55, К.3 — saved variants, К.4 — Excel and КП in the web, К.5 — Spanish (Deploy/56) and docs, done 18.10.2026; К.6 — desktop and Ш3 onto the engine, not started; the КП generator `CpOneDocGenerator` is shared — К-24, К-27, К-34 changed the desktop КП too; prod web needs an absolute `ProposalTemplateFolder` + read rights, `Deploy/web-deploy.md`). Read before touching the calculator, Шаблон №3 price estimate or `pc_*` procedures.
- Protector in the web: `docs/tasks/web-protector.md` — the former separate admin app (users, groups, rights, user coefficients, admin password, window remainder recalculation, system settings) ported to the web, admin-only: six items appended to «Администрация» by code (not in `iMenu`), server gate `AdminScreens.EnsureAllowed` on Protector entities plus `AdminCommands` for direct procedure calls; Protector classes without WinForms linked into `FogSoft.Core` from `Protector/Domain` (web prod build must include that folder, `Deploy/web-deploy.md`); stages П.0–П.5 done 11.12.2026, Deploy/105, 107, 108, 113 (translations), licenses removed (Deploy/106). Read before touching users, groups, rights or the admin menu in the web.
- Package discount prime limit: `docs/tasks/package-discount-prime-limit.md` — setting «Максимальный процент прайма (%):» of the package-discount price list (`PackageDiscountPriceList.maxPrimePercent`, default 100), linear campaigns only; prime = window priced at the day maximum of the station's regular (not module-only) paid (price > 0) windows, a single-price day has no prime, issues in zero-price windows are not counted (customer, 19.11.2026); share `Campaign.primePercent` written by `ActionRecalculate` (one pass over issues `#ActionIssue`, rule only in `hlp_ActionCampaignPrimePercent`), check in `hlp_ActionDiscountCalculate`; price calculator (desktop and web) and Шаблон №3 estimate pass prime seconds `@primes` (`PackageDiscountPrime`, К-35); stats lines «Прайм» / «Прайм, макс.» in desktop and web, Deploy/97, recalc timings. Read before touching `ActionRecalculate`, package discounts or `pc_*` package procedures.
## Scenario maps

Detailed scenario investigations are stored in:
- `docs/scenarios/issue-add-click-to-db.md` — adding an advertising issue by clicking a cell in `_tariffGrid` / `RollerIssuesGrid3`, from UI click to `IssueIUD`, `ActionRecalculate`, and UI refresh.
- `docs/scenarios/range-issue-add-click-to-db.md` — adding issues across all massmedia in one click via `TariffWithRangeGrid` / `AddRangeIssues`.
- `docs/scenarios/template-issue-generation.md` — bulk issue generation via `FrmTemplate` / `FrmTemplate2` / `FrmGenerator`; covers Simple and TimePeriod templates, prime/non-prime split, linear vs range comparison, and gap analysis for range TimePeriod support.
- `docs/scenarios/campaign-edit-form-load.md` — data-loading chain when initializing the campaign edit form (`CampaignForm`): pricelist → `TariffWindowRetrieve` grid → `Grid` issue marking → rollers/stats; entry points, SQL procedures, and where original-window time enters the layout.
- `docs/scenarios/template3-roller-distribution.md` — Шаблон №3 (`FrmTemplate3`): multiple rollers with individual quotas, price estimate reusing `PriceCalculatorGrid`, and `RollerAllocationQueue` round-robin distribution shared by linear (`FrmGenerator`) and range (`TariffWithRangeGrid`) generation paths.
Before changing issue creation logic, read the relevant scenario map first.

Communication style:
- Be concise.
- Prefer targeted patches.
- Explain risky assumptions.
- Do not do unrelated formatting churn.