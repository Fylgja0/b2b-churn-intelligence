"""Lightweight runtime compatibility shim for pickled model artifacts.

Older `.joblib` artifacts reference
`ml.src.models.probability_calibration_experiment.BalancedSampleWeightClassifier`.
Copying this shim into the ML runtime image avoids bundling training/EDA modules
and heavy visualization dependencies such as matplotlib.
"""

from ml.src.models.balanced_sample_weight import (
    BalancedSampleWeightClassifier,
    _estimator_has,
)

__all__ = ["BalancedSampleWeightClassifier", "_estimator_has"]
