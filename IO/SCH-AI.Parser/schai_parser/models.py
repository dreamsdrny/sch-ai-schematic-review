from __future__ import annotations

from datetime import datetime, timezone

from pydantic import BaseModel, ConfigDict, Field, model_validator
from pydantic.alias_generators import to_camel


class CamelModel(BaseModel):
    model_config = ConfigDict(
        alias_generator=to_camel,
        populate_by_name=True,
        extra="ignore",
        allow_inf_nan=False,
    )

    @model_validator(mode="after")
    def validate_schema(self):
        if "schema_version" in type(self).model_fields:
            expected = type(self).model_fields["schema_version"].default
            if self.schema_version != expected:
                raise ValueError(f"unsupported schemaVersion: {self.schema_version}")
        return self


class DesignSummary(CamelModel):
    page_count: int = 0
    component_count: int = 0
    pin_count: int = 0
    net_count: int = 0
    ic_count: int = 0
    single_pin_net_count: int = 0
    unconnected_pin_count: int = 0
    unnamed_net_count: int = 0


class PageModel(CamelModel):
    id: str = ""
    name: str = ""
    number: int = 0
    part_count: int = 0
    wire_count: int = 0
    net_count: int = 0


class ComponentModel(CamelModel):
    id: str = ""
    ref_des: str = ""
    value: str = ""
    part_number: str = ""
    footprint: str = ""
    description: str = ""
    part_type: str = ""
    source_library: str = ""
    source_part: str = ""
    page: str = ""
    occurrence_path: str = ""
    pin_count: int = 0
    is_ic: bool = False
    location_x: int = 0
    location_y: int = 0
    rotation: int = 0
    is_mirrored: bool = False
    properties: dict[str, str] = Field(default_factory=dict)


class PinModel(CamelModel):
    properties: dict[str, str] = Field(default_factory=dict)
    id: str = ""
    component_id: str = ""
    ref_des: str = ""
    page: str = ""
    number: str = ""
    name: str = ""
    type: str = ""
    type_code: int = 0
    net_id: str = ""
    net_name: str = ""
    is_no_connect: bool = False
    is_power: bool = False
    is_ground: bool = False


class NetMemberModel(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    pin_id: str = ""
    pin_number: str = ""
    pin_name: str = ""
    pin_type: str = ""
    page: str = ""


class NetModel(CamelModel):
    id: str = ""
    name: str = ""
    display_name: str = ""
    page: str = ""
    pages: list[str] = Field(default_factory=list)
    is_power: bool = False
    is_ground: bool = False
    pin_count: int = 0
    aliases: list[str] = Field(default_factory=list)
    properties: dict[str, str] = Field(default_factory=dict)
    members: list[NetMemberModel] = Field(default_factory=list)
    is_high_speed: bool = False
    signal_class: str = ""
    topology: str = ""
    target_impedance: str = ""
    impedance_control: bool = False
    length_match_group: str = ""


class SchematicAnnotation(CamelModel):
    text: str = ""
    page: str = ""
    source: str = ""
    net_names: list[str] = Field(default_factory=list)
    human_reviewed: bool = False
    evidence: str = ""


class DesignModel(CamelModel):
    extraction_errors: list[dict] = Field(default_factory=list)
    annotations: list[SchematicAnnotation] = Field(default_factory=list)
    source_kind: str = ""
    extraction_confidence: str = ""
    human_reviewed: bool = False
    pending_review_count: int = 0
    reviewer: str = ""
    reviewed_utc: datetime | None = None
    schema_version: str = "sch-data/1.0"
    design_id: str = ""
    name: str = ""
    source_file: str = ""
    source_hash: str = ""
    cadence_version: str = "17.4"
    extractor_version: str = "0.1.0"
    generated_at: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))
    summary: DesignSummary = Field(default_factory=DesignSummary)
    pages: list[PageModel] = Field(default_factory=list)
    components: list[ComponentModel] = Field(default_factory=list)
    pins: list[PinModel] = Field(default_factory=list)
    nets: list[NetModel] = Field(default_factory=list)


class CheckFinding(CamelModel):
    rule_id: str = ""
    title: str = ""
    status: str = "Unknown"
    severity: str = "Info"
    message: str = ""
    evidence: str = ""
    component_id: str | None = None
    net_id: str | None = None
    pin_id: str | None = None
    page: str | None = None

    @model_validator(mode="after")
    def validate_enums(self):
        if self.status not in {"Pass", "Fail", "Warning", "Review", "NotApplicable", "Unknown", "Manual"}:
            raise ValueError("invalid finding status")
        if self.severity not in {"Info", "Low", "Medium", "High", "Critical"}:
            raise ValueError("invalid finding severity")
        return self


class IcPinRelation(CamelModel):
    pin_number: str = ""
    pin_name: str = ""
    pin_type: str = ""
    net_id: str = ""
    net_name: str = ""
    is_power: bool = False
    is_ground: bool = False
    connected_components: list[NetMemberModel] = Field(default_factory=list)
    decoupling_capacitors: list[str] = Field(default_factory=list)


class IcRelation(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    value: str = ""
    part_number: str = ""
    page: str = ""
    pin_count: int = 0
    pins: list[IcPinRelation] = Field(default_factory=list)


class AnalysisResult(CamelModel):
    schema_version: str = "schai/analysis/1.0"
    design_id: str = ""
    generated_at: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))
    summary: DesignSummary = Field(default_factory=DesignSummary)
    findings: list[CheckFinding] = Field(default_factory=list)
    ic_relations: list[IcRelation] = Field(default_factory=list)


class FactPowerRail(CamelModel):
    net_id: str = ""
    net: str = ""
    voltage: str = ""
    source_refs: list[str] = Field(default_factory=list)
    load_ics: list[str] = Field(default_factory=list)
    decoupling_caps: list[str] = Field(default_factory=list)
    other_refs: list[str] = Field(default_factory=list)
    pin_count: int = 0
    page: str = ""


class FactComponent(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    value: str = ""
    part_number: str = ""
    description: str = ""
    kind: str = ""
    nets: list[str] = Field(default_factory=list)
    page: str = ""


class FactConnector(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    value: str = ""
    pin_count: int = 0
    gnd_pins: int = 0
    nets: list[str] = Field(default_factory=list)
    high_speed_nets: list[str] = Field(default_factory=list)
    unconnected_pins: list[str] = Field(default_factory=list)
    page: str = ""


class FactClock(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    value: str = ""
    kind: str = ""
    output_nets: list[str] = Field(default_factory=list)
    load_caps: list[str] = Field(default_factory=list)
    target_refs: list[str] = Field(default_factory=list)
    page: str = ""


class FactReset(CamelModel):
    net_id: str = ""
    net: str = ""
    drivers: list[str] = Field(default_factory=list)
    receivers: list[str] = Field(default_factory=list)
    pull_up: list[str] = Field(default_factory=list)
    pull_down: list[str] = Field(default_factory=list)
    series_resistors: list[str] = Field(default_factory=list)
    caps_to_gnd: list[str] = Field(default_factory=list)
    page: str = ""


class FactJtagPin(CamelModel):
    component_id: str = ""
    pin_id: str = ""
    ref_des: str = ""
    pin_number: str = ""
    pin_name: str = ""
    net: str = ""
    pull: str = ""
    page: str = ""


class FactTestPoint(CamelModel):
    component_id: str = ""
    ref_des: str = ""
    net: str = ""
    near_ground_tp: str = ""
    page: str = ""


class FactDiffPair(CamelModel):
    positive_id: str = ""
    negative_id: str = ""
    base: str = ""
    positive: str = ""
    negative: str = ""
    page: str = ""


class DesignFacts(CamelModel):
    schema_version: str = "schai/facts/1.0"
    design_id: str = ""
    generated_at: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))
    power_rails: list[FactPowerRail] = Field(default_factory=list)
    connectors: list[FactConnector] = Field(default_factory=list)
    clocks: list[FactClock] = Field(default_factory=list)
    protection: list[FactComponent] = Field(default_factory=list)
    resets: list[FactReset] = Field(default_factory=list)
    jtag_pins: list[FactJtagPin] = Field(default_factory=list)
    test_points: list[FactTestPoint] = Field(default_factory=list)
    differential_pairs: list[FactDiffPair] = Field(default_factory=list)
    ddr_refs: list[str] = Field(default_factory=list)
    ethernet_refs: list[str] = Field(default_factory=list)
    summary: dict[str, int] = Field(default_factory=dict)


class HsEndpoint(CamelModel):
    ref_des: str = ""
    pin_number: str = ""
    pin_name: str = ""
    pin_type: str = ""
    part_type: str = ""
    page: str = ""


class HsTermination(CamelModel):
    ref_des: str = ""
    value: str = ""
    kind: str = ""
    net_a: str = ""
    net_b: str = ""
    page: str = ""


class HighSpeedNet(CamelModel):
    net_id: str = ""
    annotated_impedance: str = ""
    expected_impedance: str = ""
    impedance_check: str = ""
    annotation_source: str = ""
    signal_rate_mbps: float | None = None
    signal_clock_mhz: float | None = None
    rate_check: str = ""
    check_rule: str = ""
    check_conditions: str = ""
    check_evidence: str = ""
    net: str = ""
    signal_class: str = ""
    topology: str = ""
    rate_hint: str = ""
    clock_mhz: float | None = None
    confidence: str = "Low"
    is_high_speed: bool = False
    matched_by: list[str] = Field(default_factory=list)
    target_impedance: str = ""
    impedance_tolerance: str = ""
    impedance_control: bool = False
    length_match_group: str = ""
    skew_spec: str = ""
    terminations: list[HsTermination] = Field(default_factory=list)
    endpoints: list[HsEndpoint] = Field(default_factory=list)
    pages: list[str] = Field(default_factory=list)
    evidence: str = ""
    source: str = "derived"
    notes: str = ""


class HighSpeedReport(CamelModel):
    rule_source: str = "builtin advisory rules"
    unassigned_annotations: list[SchematicAnnotation] = Field(default_factory=list)
    schema_version: str = "schai/highspeed/1.0"
    design_id: str = ""
    generated_at: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))
    clock_mhz_threshold: float = 50.0
    data_mbps_threshold: float = 100.0
    summary: dict[str, int] = Field(default_factory=dict)
    class_counts: dict[str, int] = Field(default_factory=dict)
    nets: list[HighSpeedNet] = Field(default_factory=list)
