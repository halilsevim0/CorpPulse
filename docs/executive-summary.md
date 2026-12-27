# Executive Summary: why growth is not turning into cash

**For:** NovaTech management · **Period:** Dec 2025 – Nov 2026 · **As of:** 1 Dec 2026
*NovaTech is a fictional company and all data is synthetic.*

## The problem

Monthly net revenue grew from ₺1.02M to ₺5.72M, but net margin fell from 51.5% to 42.8%, and ₺7.11M of invoiced revenue is overdue. We are selling more, earning less on each sale and waiting longer for the money.

## Three findings

| # | Finding | Evidence |
|---|---|---|
| 1 | **POS hardware loses money.** Its list margin is only 15%, and it is sold with an average discount of 21.9% (Enterprise) or 13.0% (SME). | ₺219K loss for the year. 132 of 133 Enterprise lines were sold below cost. |
| 2 | **Overdue cash is concentrated.** Most of it sits with SME customers, and more than half is over 90 days late. | SME holds 88% (₺6.26M). Three customers owe 27%. ₺3.72M is over 90 days late. |
| 3 | **Five customers have stopped ordering, and they still owe us.** | No order for 102–110 days. They brought in ₺5.07M in the period and owe ₺0.62M. |

## Three recommendations

| # | Action | Owner | Expected effect |
|---|---|---|---|
| 1 | Cap the POS discount at 10%. Require approval for any exception. | Sales | About **+₺377K** profit a year: POS moves from a ₺219K loss to a ₺158K profit. |
| 2 | Start collection calls with the three largest debtors, then all invoices over 90 days late. | Finance | The three largest alone owe **₺1.89M**. |
| 3 | Contact the five silent customers this week. Discuss the open debt and the next order in the same call. | Account management | **₺5.07M** of yearly revenue is at risk. |

## Decision needed

Approve the 10% POS discount cap. It is the only one of the three actions that changes a sales rule.

## What to keep in mind

- The ₺377K estimate assumes the same sales volume. Some customers may buy less at a higher price, so test the cap for one quarter.
- "Stopped ordering" means no invoice for more than 90 days. It is a warning sign, not proof that the customer has left.
- Overdue status comes from the source system. An invoice wrongly left as *Pending* would make the overdue total too low.

**Sources:** [`05_management_analysis.sql`](../database/05_management_analysis.sql) · [Analysis workbook](../reports/CorpPulse_Analysis.xlsx) · [Power BI report](../powerbi/CorpPulse.pbix)
