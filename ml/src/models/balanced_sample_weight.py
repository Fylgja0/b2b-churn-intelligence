"""Lightweight BalancedSampleWeightClassifier wrapper for training and inference."""

from __future__ import annotations

from typing import Any

import numpy as np
from sklearn.base import BaseEstimator, ClassifierMixin, clone
from sklearn.utils.metaestimators import available_if
from sklearn.utils.validation import check_is_fitted
from sklearn.utils.class_weight import compute_sample_weight


def _estimator_has(attr: str):
    """Predicate for `available_if` delegating attribute checks to wrapped estimator."""

    def check(self: BalancedSampleWeightClassifier) -> bool:
        if hasattr(self, "estimator_"):
            return hasattr(self.estimator_, attr)
        return hasattr(self.estimator, attr)

    return check


class BalancedSampleWeightClassifier(ClassifierMixin, BaseEstimator):
    """
    Scikit-learn compatible classifier wrapper that computes balanced sample weights
    strictly from the `y` labels passed to each `fit(X, y)` call.

    Designed for nested cross-validation (`CalibratedClassifierCV`) so every inner
    and outer training fold computes `compute_sample_weight("balanced", y=y)`
    exclusively from its own training labels without leaking outer fold weights.
    """

    def __init__(self, estimator: BaseEstimator) -> None:
        self.estimator = estimator

    def fit(self, X: Any, y: Any) -> BalancedSampleWeightClassifier:
        """Clone base estimator and fit with fold-local balanced sample weights."""
        y_arr = np.asarray(y)
        sample_weight = compute_sample_weight(class_weight="balanced", y=y_arr)
        fitted = clone(self.estimator)
        fitted.fit(X, y_arr, classifier__sample_weight=sample_weight)
        self.estimator_ = fitted
        self.classes_ = fitted.classes_
        return self

    def predict(self, X: Any) -> np.ndarray:
        """Delegate class predictions to the fitted base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.predict(X)

    def predict_proba(self, X: Any) -> np.ndarray:
        """Delegate class probability predictions to the fitted base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.predict_proba(X)

    @available_if(_estimator_has("decision_function"))
    def decision_function(self, X: Any) -> np.ndarray:
        """Delegate decision function scores when supported by the base estimator."""
        check_is_fitted(self, "estimator_")
        return self.estimator_.decision_function(X)
