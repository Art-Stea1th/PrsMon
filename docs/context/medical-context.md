# Clinical & Scientific Context: Circadian Blood Pressure Rhythms

This document outlines the established scientific consensus and clinical guidelines (including European Society of Hypertension [ESH 2023] and American Heart Association [AHA 2025] positions) on blood pressure circadian rhythms, evening/nocturnal hypertension, and diurnal patterns.

---

## 1. The Circadian Rhythm of Blood Pressure

In healthy individuals, blood pressure (BP) is not static; it exhibits a highly predictable 24-hour variation driven by the body's internal master clock (suprachiasmatic nucleus) and neurohumoral fluctuations.

```
  BP Level
    ▲
    │      ┌───────┐
    │     ╱         ╲
    │    ╱           ╲             ◄── Daytime Awake (Active, higher sympathetic tone)
    │   ╱             ╲
    │  ╱               ╲     ╱──┐
    │ ╱                 ╲___╱   │  ◄── Nocturnal Dip 10-20% (Sleep, lower sympathetic tone)
    └─┴───────────────────┴─────┴────────────────► Time
     06:00               22:00 06:00
```

- **Daytime (Awake):** Higher sympathetic nervous system tone, increased physical activity, and cortisol release keep BP elevated.
- **Nighttime (Asleep):** BP naturally declines due to a drop in sympathetic tone and a corresponding rise in parasympathetic (vagal) activity.
- **Morning Surge:** Upon waking, a rapid, steep rise in BP occurs, coinciding with the peak incidence of acute cardiovascular events (strokes, myocardial infarctions).

---

## 2. Dipping Phenotypes

Clinical practice evaluates the **nocturnal dip**, which is the percentage decline in average blood pressure during sleep compared to the daytime awake average:

$$\text{Dip \%} = \frac{\text{Mean Awake BP} - \text{Mean Asleep BP}}{\text{Mean Awake BP}} \times 100$$

Based on this percentage, patients are categorized into four distinct hemodynamic phenotypes:

| Phenotype | Nocturnal Dip % | Clinical Profile & Cardiovascular (CV) Risk |
| :--- | :--- | :--- |
| **Normal Dipper** | **10% – 20%** | **Baseline/Normal Risk.** This represents the healthy physiological drop. |
| **Nondipper** | **< 10%** | **Elevated Risk.** Associated with increased target organ damage (TOD), chronic kidney disease progression, left ventricular hypertrophy (LVH), and cardiovascular mortality. |
| **Reverse Dipper (Riser)** | **< 0%** (Night BP > Day BP) | **Extreme/Highest Risk.** Extremely strong correlation with clinical events, stroke, autonomic neuropathy, and severe heart failure. |
| **Extreme Dipper** | **> 20%** | **Complex Risk Profile.** While it reduces cardiac workload, a drop this steep in elderly patients or those on aggressive medication can cause cerebral or coronary hypoperfusion, increasing ischemic stroke risks. |

---

## 3. Evening and Nocturnal Hypertension

Nocturnal hypertension (elevated absolute nighttime blood pressure) is considered a more sensitive predictor of target organ damage and cardiovascular events than daytime clinic measurements.

### Clinical Diagnostic Thresholds (Nighttime Average)
* **European Society of Hypertension (ESH 2023):** $\ge 120/70 \text{ mmHg}$
* **American Heart Association / ACC (2025):** $\ge 110/65 \text{ mmHg}$

### Isolated Nocturnal Hypertension (INH)
A critical masked phenotype where a patient has completely normal daytime home/clinic BP ($< 130/80 \text{ mmHg}$) but meets the criteria for nocturnal hypertension. Because standard clinic measurements miss this entirely, it can only be accurately diagnosed via **Ambulatory Blood Pressure Monitoring (ABPM)** or structured nighttime home blood pressure monitoring (HBPM) with specialized timed-inflation cuffs.

---

## 4. Pathophysiological Causes of Evening & Nocturnal Elevation

When blood pressure fails to dip in the evening, or rises abnormally, it is usually driven by one or more of the following physiological triggers:

### A. Impaired Renal Sodium Handling (Salt-Sensitivity)
In healthy bodies, excess daytime sodium is rapidly excreted. In salt-sensitive individuals or patients with mild chronic kidney disease (CKD), the kidneys cannot clear daytime sodium efficiently. 
* To compensate, the body maintains high sympathetic activity and elevates arterial pressure in the evening and night.
* This high nocturnal pressure increases renal perfusion, forcing sodium excretion through **pressure natriuresis** at the expense of nocturnal vascular strain.

### B. Autonomic Nervous System (ANS) Imbalance
A healthy transition to sleep requires a "sympathetic-to-parasympathetic switch." Chronic stress, anxiety, poor sleep hygiene, sleep deprivation, or diabetic autonomic neuropathy can cause persistent evening sympathetic activation, preventing the vessel walls from relaxing.

### C. Obstructive Sleep Apnea (OSA)
In sleep apnea, repetitive upper airway collapse causes intermittent hypoxia. 
* Each hypoxic episode triggers an intense, acute sympathetic surge, waking the brain slightly and causing sudden spike-surges in blood pressure.
* This repetitive cycle completely flattens or reverses the nocturnal dipping curve.

### D. Behavioral & Endocrine Factors
* **High Evening Sodium Intake:** Large, salty dinners shift the excretion load entirely to nighttime.
* **Inactivity:** Sedentary lifestyles blunt the natural circadian rhythm of vascular compliance.
* **Melatonin Deficiencies:** Melatonin acts as a natural vascular regulator; a lower night-to-day melatonin ratio is strongly linked to non-dipping patterns.

---

## 5. Clinical Management and the "Bedtime Dosing" Controversy

### Chronotherapy (Dosing Time)
For several years, this area was heavily debated due to the *Hygia Chronotherapy Trial*, which asserted that routinely taking blood pressure medication at bedtime instead of in the morning cut cardiovascular events in half.

* **The Scientific Correction:** Subsequent rigorous, independent, large-scale randomized trials—most notably the **TIME Trial** (published in *The Lancet*)—completely refuted this claim. They tracked over 21,000 patients and found **absolutely no difference** in heart attacks, strokes, or vascular deaths between morning and evening dosing.
* **Current Guideline Consensus:** Both the ESH and AHA guidelines state that **medication compliance is the single most critical factor**. Antihypertensive medications should be taken at whichever time of day is most convenient for the patient to ensure they never skip a dose.
* **Pharmacological Preference:** Rather than shifting timing, clinicians heavily favor **long-acting, true 24-hour antihypertensive agents** (or fixed-dose combinations) that provide stable, round-the-clock coverage, naturally preserving the nocturnal dipping pattern without relying on evening pill-taking.

---

## 6. Meaning for PrsMon

As a personal pressure monitoring dashboard, these scientific facts guide our design:

1. **Morning/Evening Period Differentiation:** We must explicitly tag measurements as morning (`Morning`) or evening (`Evening`) rather than just sorting by raw time. This allows the dashboard to compute the morning-to-evening trends and warn about non-dipping patterns.
2. **Flagging Missing Context:** A single evening home reading is not a perfect proxy for sleep monitoring, but consistently high evening values compared to morning values can serve as an early warning sign to discuss with a physician (prompting them to order a formal 24-hour ABPM).
3. **Plausibility Ranges:** Bounding thresholds should adapt to sleep schedules to catch true abnormalities without throwing false positives on healthy physiological dips.
