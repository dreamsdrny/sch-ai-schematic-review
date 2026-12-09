# SCH-AI Capture extraction adapter.
# This script only reads design facts. It does not modify the source design.

package require json::write
json::write indented 0

set gDsn ""
set gOut ""
set gDll ""
set gCadence ""

for {set i 0} {$i < [llength $argv]} {incr i} {
    set arg [lindex $argv $i]
    switch -- $arg {
        --dsn {
            incr i
            set gDsn [lindex $argv $i]
        }
        --out {
            incr i
            set gOut [lindex $argv $i]
        }
        --dll {
            incr i
            set gDll [lindex $argv $i]
        }
        --cadence {
            incr i
            set gCadence [lindex $argv $i]
        }
        default {
            puts stderr "Unknown argument: $arg"
            exit 2
        }
    }
}

if {$gDll eq "" && $gCadence ne ""} {
    set gDll [file join $gCadence tools bin orDb_Dll_Tcl64.dll]
}

if {$gDsn eq "" || $gOut eq "" || $gDll eq ""} {
    puts stderr "Usage: tclsh extract_design.tcl --dsn <file.dsn> --out <dir> --dll <orDb_Dll_Tcl64.dll>"
    exit 2
}

if {![file exists $gDsn]} {
    puts stderr "Design file not found: $gDsn"
    exit 2
}

if {[catch {load [file normalize $gDll] DboTclWriteBasic} loadError]} {
    puts stderr "Unable to load Capture Tcl database: $loadError"
    exit 2
}

file mkdir $gOut

set gDesignFile [open [file join $gOut design.json] w]
set gPagesFile [open [file join $gOut pages.jsonl] w]
set gComponentsFile [open [file join $gOut components.jsonl] w]
set gPinsFile [open [file join $gOut pins.jsonl] w]
set gNetsFile [open [file join $gOut nets.jsonl] w]
set gErrorsFile [open [file join $gOut errors.jsonl] w]
set gAnnotationsFile [open [file join $gOut annotations.jsonl] w]
set gGraphicsFile [open [file join $gOut graphics.jsonl] w]
fconfigure $gDesignFile -encoding utf-8
fconfigure $gPagesFile -encoding utf-8
fconfigure $gComponentsFile -encoding utf-8
fconfigure $gPinsFile -encoding utf-8
fconfigure $gNetsFile -encoding utf-8
fconfigure $gErrorsFile -encoding utf-8
fconfigure $gAnnotationsFile -encoding utf-8
fconfigure $gGraphicsFile -encoding utf-8

set gNull "NULL"
set gStatus [DboState]
set gPageCount 0
set gComponentCount 0
set gPinCount 0
set gNetCount 0

proc jstr {value} {
    return [json::write string $value]
}

proc jbool {value} {
    if {$value} {
        return true
    }
    return false
}

proc write_json_line {channel value} {
    puts $channel $value
    flush $channel
}

proc get_string {object method} {
    set value [DboTclHelper_sMakeCString]
    if {[catch {$object $method $value} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $value]
}

proc get_effective_prop {object name} {
    set propName [DboTclHelper_sMakeCString $name]
    set propValue [DboTclHelper_sMakeCString]
    if {[catch {$object GetEffectivePropStringValue $propName $propValue} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $propValue]
}

proc get_point_x {object} {
    if {[catch {set point [$object GetLocation $::gStatus]} error]} {
        return 0
    }
    if {$point eq $::gNull} {
        return 0
    }
    return [DboTclHelper_sGetCPointX $point]
}

proc get_point_y {object} {
    if {[catch {set point [$object GetLocation $::gStatus]} error]} {
        return 0
    }
    if {$point eq $::gNull} {
        return 0
    }
    return [DboTclHelper_sGetCPointY $point]
}

proc get_occurrence_path {object rootOccurrence} {
    if {$rootOccurrence eq $::gNull} {
        return ""
    }

    if {[catch {set occurrence [$object GetObjectOccurrence $rootOccurrence]} error]} {
        return ""
    }
    if {$occurrence eq $::gNull} {
        return ""
    }

    if {[catch {set instOccurrence [DboOccurrenceToDboInstOccurrence $occurrence]} error]} {
        return ""
    }
    if {$instOccurrence eq $::gNull} {
        return ""
    }

    set path [DboTclHelper_sMakeCString]
    if {[catch {$instOccurrence GetPathName $path} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $path]
}

proc get_net_aliases {net} {
    set aliases [list]
    if {[catch {
        DboNetAliasesIter aliasIter $net
        set aliasName [DboTclHelper_sMakeCString]
        set aliasStatus [aliasIter NextAlias $aliasName]
        while {[$aliasStatus OK] == 1} {
            set text [DboTclHelper_sGetConstCharPtr $aliasName]
            if {$text ne ""} {
                lappend aliases $text
            }
            set aliasStatus [aliasIter NextAlias $aliasName]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "alias"] \
            net [jstr $net] \
            message [jstr $error]]
    }
    return $aliases
}

proc get_object_properties {object} {
    set pairs [list]
    if {[catch {
        set propIter [$object NewEffectivePropsIter $::gStatus]
        set propName [DboTclHelper_sMakeCString]
        set propValue [DboTclHelper_sMakeCString]
        set propType [DboTclHelper_sMakeDboValueType]
        set propEditable [DboTclHelper_sMakeInt]
        set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
        while {[$propStatus OK] == 1} {
            set name [DboTclHelper_sGetConstCharPtr $propName]
            set text [DboTclHelper_sGetConstCharPtr $propValue]
            if {$name ne ""} {
                lappend pairs $name [jstr $text]
            }
            set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "properties"] \
            object [jstr $object] \
            message [jstr $error]]
    }
    return [json::write object {*}$pairs]
}

proc get_net_members {net pageName} {
    set members [list]
    if {[catch {
        DboNetPortInstsIter portIter $net $::IterDefs_ALL
        set port [portIter NextPortInst $::gStatus]
        while {$port ne $::gNull} {
            set owner [$port GetOwner]
            set refDes ""
            if {$owner ne $::gNull} {
                set refDes [get_string $owner GetReference]
            }

            set pinNumber [get_string $port GetPinNumber]
            set pinName [get_string $port GetPinName]
            set pinTypeCode 0
            catch {set pinTypeCode [$port GetPinType $::gStatus]}
            set isNoConnect 0
            catch {set isNoConnect [$port GetIsNoConnect $::gStatus]}

            set ownerPath [get_occurrence_path $owner $::gRootOccurrence]
            set member [json::write object \
                componentKey [jstr "$pageName|$refDes|$ownerPath"] \
                refDes [jstr $refDes] \
                pinNumber [jstr $pinNumber] \
                pinName [jstr $pinName] \
                pinTypeCode $pinTypeCode \
                pinType [jstr "TYPE_$pinTypeCode"] \
                isNoConnect [jbool $isNoConnect] \
                page [jstr $pageName]]
            lappend members $member
            set port [portIter NextPortInst $::gStatus]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "net-member"] \
            net [jstr $net] \
            message [jstr $error]]
    }
    return $members
}

proc is_power_net {name} {
    return [regexp -nocase {(VCC|VDD|VSS|GND|VBAT|VDDA|VDDIO|VIN|PWR|POWER|AGND|DGND|PGND|(^|[^0-9])3V3([^0-9]|$)|(^|[^0-9])5V([^0-9]|$)|(^|[^0-9])1V8([^0-9]|$)|(^|[^0-9])12V([^0-9]|$)|(^|[^0-9])24V([^0-9]|$))} $name]
}

proc is_ground_net {name} {
    return [regexp -nocase {(GND|VSS|AGND|DGND|PGND|EARTH)} $name]
}

# Geometry export for the schematic viewer. Coordinates are DBO document units
# (1 unit = 1/DocUnitsPerInch inch). Page raw sizes are reported in 1/1000 of the
# paper unit (mil for inch pages, micrometre for metric pages) and are normalized
# by the reader.
proc point_xy {point} {
    if {$point eq $::gNull} {
        return [list 0 0]
    }
    return [list [DboTclHelper_sGetCPointX $point] [DboTclHelper_sGetCPointY $point]]
}

# Returns {x1 y1 x2 y2} for an object's bounding box, or an empty list.
# Some DBO getters take the state argument and some do not; try both.
proc rect_points {object} {
    set rect $::gNull
    catch { set rect [$object GetBoundingBox $::gStatus] }
    if {$rect eq $::gNull} {
        catch { set rect [$object GetBoundingBox] }
    }
    if {$rect eq $::gNull} {
        return ""
    }
    set topLeft [DboTclHelper_sGetCRectTopLeft $rect]
    set bottomRight [DboTclHelper_sGetCRectBottomRight $rect]
    return [list \
        [DboTclHelper_sGetCPointX $topLeft] \
        [DboTclHelper_sGetCPointY $topLeft] \
        [DboTclHelper_sGetCPointX $bottomRight] \
        [DboTclHelper_sGetCPointY $bottomRight]]
}

proc get_title_string {titleBlock method} {
    set value [DboTclHelper_sMakeCString]
    if {[catch {$titleBlock $method $value} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $value]
}

proc export_page_graphics {page pageName} {
    set partCount 0
    # Wires: exact polylines with net association.
    if {[catch {
        set wireIter [$page NewWiresIter $::gStatus]
        set wire [$wireIter NextWire $::gStatus]
        while {$wire ne $::gNull} {
            set isBus 0
            set typeCode 0
            catch { set typeCode [$wire GetObjectType] }
            if {$typeCode == $::DboBaseObject_WIRE_BUS} {
                set isBus 1
            }
            set pointCount 0
            catch { set pointCount [$wire GetPointCount $::gStatus] }
            set points [list]
            for {set i 0} {$i < $pointCount} {incr i} {
                set point [$wire GetPoint $i $::gStatus]
                if {$point eq $::gNull} { continue }
                lappend points [list [DboTclHelper_sGetCPointX $point] [DboTclHelper_sGetCPointY $point]]
            }
            if {[llength $points] >= 2} {
                set pointsJson [list]
                foreach point $points {
                    lappend pointsJson [json::write array [lindex $point 0] [lindex $point 1]]
                }
                set lineWidth 0
                catch { set lineWidth [$wire GetLineWidth $::gStatus] }
                set lineStyle 0
                catch { set lineStyle [$wire GetLineStyle $::gStatus] }
                set netKey ""
                set netName ""
                set net [$wire GetNet $::gStatus]
                if {$net ne $::gNull} {
                    catch {
                        set netId [$net GetId $::gStatus]
                        set netKey "net_$netId"
                    }
                    set netName [get_string $net GetNetName]
                    if {$netName eq ""} {
                        set netName [get_string $net GetName]
                    }
                }
                write_json_line $::gGraphicsFile [json::write object \
                    kind [jstr "wire"] \
                    page [jstr $pageName] \
                    points [json::write array {*}$pointsJson] \
                    netKey [jstr $netKey] \
                    netName [jstr $netName] \
                    lineWidth $lineWidth \
                    lineStyle $lineStyle \
                    isBus [jbool $isBus]]
                # Junctions render as connection dots.
                if {[catch {
                    set junctionIter [$wire NewJunctionsIter $::gStatus]
                    set junction [$junctionIter NextJunction $::gStatus]
                    while {$junction ne $::gNull} {
                        write_json_line $::gGraphicsFile [json::write object \
                            kind [jstr "junction"] \
                            page [jstr $pageName] \
                            x [DboTclHelper_sGetCPointX $junction] \
                            y [DboTclHelper_sGetCPointY $junction]]
                        set junction [$junctionIter NextJunction $::gStatus]
                    }
                } junctionError]} {
                    write_json_line $::gErrorsFile [json::write object \
                        kind [jstr "junction"] page [jstr $pageName] message [jstr $junctionError]]
                }
                # Net name labels attached to wires.
                if {[catch {
                    set aliasIter [$wire NewAliasesIter $::gStatus]
                    set alias [$aliasIter NextAlias $::gStatus]
                    while {$alias ne $::gNull} {
                        set aliasName [get_string $alias GetName]
                        set displayName [get_string $alias GetDisplayName]
                        if {$displayName eq ""} {
                            set displayName $aliasName
                        }
                        if {$aliasName ne ""} {
                            set location [point_xy [$alias GetLocation $::gStatus]]
                            set rotation 0
                            catch { set rotation [$alias GetRotation $::gStatus] }
                            write_json_line $::gGraphicsFile [json::write object \
                                kind [jstr "alias"] \
                                page [jstr $pageName] \
                                name [jstr $aliasName] \
                                displayName [jstr $displayName] \
                                netKey [jstr $netKey] \
                                x [lindex $location 0] \
                                y [lindex $location 1] \
                                rotation $rotation]
                        }
                        set alias [$aliasIter NextAlias $::gStatus]
                    }
                } aliasError]} {
                    write_json_line $::gErrorsFile [json::write object \
                        kind [jstr "alias"] page [jstr $pageName] message [jstr $aliasError]]
                }
            }
            set wire [$wireIter NextWire $::gStatus]
        }
        delete_DboPageWiresIter $wireIter
    } wireError]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "wire-graphics"] page [jstr $pageName] message [jstr $wireError]]
    }

    # Power/ground global symbols.
    if {[catch {
        set globalIter [$page NewGlobalsIter $::gStatus]
        set global [$globalIter NextGlobal $::gStatus]
        while {$global ne $::gNull} {
            set name [get_string $global GetName]
            set netName ""
            set net [$global GetNet $::gStatus]
            if {$net ne $::gNull} {
                set netName [get_string $net GetNetName]
                if {$netName eq ""} {
                    set netName [get_string $net GetName]
                }
            }
            set location [point_xy [$global GetLocation $::gStatus]]
            set rotation 0
            catch { set rotation [$global GetRotation $::gStatus] }
            set mirror 0
            catch { set mirror [$global GetMirror $::gStatus] }
            write_json_line $::gGraphicsFile [json::write object \
                kind [jstr "global"] \
                page [jstr $pageName] \
                name [jstr $name] \
                netName [jstr $netName] \
                x [lindex $location 0] \
                y [lindex $location 1] \
                rotation $rotation \
                mirror [jbool $mirror]]
            set global [$globalIter NextGlobal $::gStatus]
        }
        delete_DboPageGlobalsIter $globalIter
    } globalError]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "global-graphics"] page [jstr $pageName] message [jstr $globalError]]
    }

    # Off-page connectors.
    if {[catch {
        set offPageIter [$page NewOffPageConnectorsIter $::gStatus $::IterDefs_ALL]
        set offPage [$offPageIter NextOffPageConnector $::gStatus]
        while {$offPage ne $::gNull} {
            set name [get_string $offPage GetName]
            set location [point_xy [$offPage GetLocation $::gStatus]]
            set rotation 0
            catch { set rotation [$offPage GetRotation $::gStatus] }
            set mirror 0
            catch { set mirror [$offPage GetMirror $::gStatus] }
            write_json_line $::gGraphicsFile [json::write object \
                kind [jstr "offpage"] \
                page [jstr $pageName] \
                name [jstr $name] \
                x [lindex $location 0] \
                y [lindex $location 1] \
                rotation $rotation \
                mirror [jbool $mirror]]
            set offPage [$offPageIter NextOffPageConnector $::gStatus]
        }
        delete_DboPageOffPageConnectorsIter $offPageIter
    } offPageError]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "offpage-graphics"] page [jstr $pageName] message [jstr $offPageError]]
    }

    # Bus entries: diagonal taps between scalar wires and bus wires.
    if {[catch {
        set busEntryIter [$page NewBusEntriesIter $::gStatus]
        set busEntry [$busEntryIter NextBusEntry $::gStatus]
        while {$busEntry ne $::gNull} {
            set startPoint [point_xy [$busEntry GetEntryPoint $::gStatus]]
            set endPoint [point_xy [$busEntry GetEndPoint $::gStatus]]
            write_json_line $::gGraphicsFile [json::write object \
                kind [jstr "busentry"] \
                page [jstr $pageName] \
                x1 [lindex $startPoint 0] \
                y1 [lindex $startPoint 1] \
                x2 [lindex $endPoint 0] \
                y2 [lindex $endPoint 1]]
            set busEntry [$busEntryIter NextBusEntry $::gStatus]
        }
        delete_DboPageBusEntriesIter $busEntryIter
    } busEntryError]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "busentry-graphics"] page [jstr $pageName] message [jstr $busEntryError]]
    }

    # Comment graphics: freehand annotations the designer placed on the page
    # (text notes, lines, boxes, ellipses, arcs, polylines, polygons).
    if {[catch {
        set commentIter [$page NewCommentGraphicsIter $::gStatus]
        set graphic [$commentIter NextCommentGraphic $::gStatus]
        while {$graphic ne $::gNull} {
            if {[catch {
            set typeCode [$graphic GetObjectType]
            if {$typeCode == $::DboBaseObject_GRAPHIC_COMMENTTEXT_INST} {
                set textInst [DboGraphicInstanceToDboGraphicCommentTextInst $graphic]
                if {$textInst ne $::gNull} {
                    set definition [$textInst GetDboCommentText]
                    if {$definition ne $::gNull} {
                        set textValue [get_string $definition GetText]
                        set location [point_xy [$definition GetLocation $::gStatus]]
                        if {$textValue ne ""} {
                            set rotation 0
                            catch { set rotation [$textInst GetRotation $::gStatus] }
                            write_json_line $::gGraphicsFile [json::write object \
                                kind [jstr "cg-text"] \
                                page [jstr $pageName] \
                                text [jstr $textValue] \
                                x [lindex $location 0] \
                                y [lindex $location 1] \
                                rotation $rotation]
                        }
                    }
                }
            } elseif {$typeCode == $::DboBaseObject_GRAPHIC_LINE_INST} {
                set lineInst [DboGraphicInstanceToDboGraphicLineInst $graphic]
                if {$lineInst ne $::gNull} {
                    set definition [$lineInst GetDboLine]
                    if {$definition ne $::gNull} {
                        set startPoint [point_xy [$definition GetStart $::gStatus]]
                        set endPoint [point_xy [$definition GetEnd $::gStatus]]
                        write_json_line $::gGraphicsFile [json::write object \
                            kind [jstr "cg-line"] \
                            page [jstr $pageName] \
                            x1 [lindex $startPoint 0] \
                            y1 [lindex $startPoint 1] \
                            x2 [lindex $endPoint 0] \
                            y2 [lindex $endPoint 1]]
                    }
                }
            } elseif {$typeCode == $::DboBaseObject_GRAPHIC_BOX_INST} {
                set boxInst [DboGraphicInstanceToDboGraphicBoxInst $graphic]
                if {$boxInst ne $::gNull} {
                    set definition [$boxInst GetDboBox]
                    if {$definition ne $::gNull} {
                        set upperLeft [point_xy [$definition GetUpperLeft $::gStatus]]
                        set lowerRight [point_xy [$definition GetLowerRight $::gStatus]]
                        write_json_line $::gGraphicsFile [json::write object \
                            kind [jstr "cg-box"] \
                            page [jstr $pageName] \
                            x1 [lindex $upperLeft 0] \
                            y1 [lindex $upperLeft 1] \
                            x2 [lindex $lowerRight 0] \
                            y2 [lindex $lowerRight 1]]
                    }
                }
            } elseif {$typeCode == $::DboBaseObject_GRAPHIC_ELLIPSE_INST} {
                set ellipseInst [DboGraphicInstanceToDboGraphicEllipseInst $graphic]
                if {$ellipseInst ne $::gNull} {
                    # DboEllipse::GetBoundingBox takes no state argument (verified on SPB 17.4).
                    set boundingBox [$ellipseInst GetBoundingBox]
                    set topLeft [DboTclHelper_sGetCRectTopLeft $boundingBox]
                    set bottomRight [DboTclHelper_sGetCRectBottomRight $boundingBox]
                    write_json_line $::gGraphicsFile [json::write object \
                        kind [jstr "cg-ellipse"] \
                        page [jstr $pageName] \
                        x1 [DboTclHelper_sGetCPointX $topLeft] \
                        y1 [DboTclHelper_sGetCPointY $topLeft] \
                        x2 [DboTclHelper_sGetCPointX $bottomRight] \
                        y2 [DboTclHelper_sGetCPointY $bottomRight]]
                }
            } elseif {$typeCode == $::DboBaseObject_GRAPHIC_ARC_INST} {
                set arcInst [DboGraphicInstanceToDboGraphicArcInst $graphic]
                if {$arcInst ne $::gNull} {
                    set definition [$arcInst GetDboArc]
                    if {$definition ne $::gNull} {
                        set startPoint [point_xy [$definition GetStart $::gStatus]]
                        set endPoint [point_xy [$definition GetEnd $::gStatus]]
                        # Bounding box refines arc reconstruction; the state argument is
                        # optional on some versions, so fall back to endpoints only.
                        set arcBox ""
                        catch { set arcBox [rect_points $definition] }
                        if {[llength $arcBox] == 4} {
                            set boxJson [list \
                                [json::write array [lindex $arcBox 0] [lindex $arcBox 1]] \
                                [json::write array [lindex $arcBox 2] [lindex $arcBox 3]]]
                            write_json_line $::gGraphicsFile [json::write object \
                                kind [jstr "cg-arc"] \
                                page [jstr $pageName] \
                                x1 [lindex $startPoint 0] \
                                y1 [lindex $startPoint 1] \
                                x2 [lindex $endPoint 0] \
                                y2 [lindex $endPoint 1] \
                                bbox [json::write array {*}$boxJson]]
                        } else {
                            write_json_line $::gGraphicsFile [json::write object \
                                kind [jstr "cg-arc"] \
                                page [jstr $pageName] \
                                x1 [lindex $startPoint 0] \
                                y1 [lindex $startPoint 1] \
                                x2 [lindex $endPoint 0] \
                                y2 [lindex $endPoint 1]]
                        }
                    }
                }
            } elseif {$typeCode == $::DboBaseObject_GRAPHIC_POLYLINE_INST || $typeCode == $::DboBaseObject_GRAPHIC_POLYGON_INST} {
                set closed [expr {$typeCode == $::DboBaseObject_GRAPHIC_POLYGON_INST}]
                if {$closed} {
                    set polyInst [DboGraphicInstanceToDboGraphicPolygonInst $graphic]
                } else {
                    set polyInst [DboGraphicInstanceToDboGraphicPolylineInst $graphic]
                }
                if {$polyInst ne $::gNull} {
                    if {$closed} {
                        set definition [$polyInst GetDboPolygon]
                    } else {
                        set definition [$polyInst GetDboPolyline]
                    }
                    if {$definition ne $::gNull} {
                        set pointsJson [list]
                        catch {
                            set pointIter [$definition NewPointsIter $::gStatus]
                            set point [$pointIter NextPoint $::gStatus]
                            while {$point ne $::gNull} {
                                lappend pointsJson [json::write array \
                                    [DboTclHelper_sGetCPointX $point] \
                                    [DboTclHelper_sGetCPointY $point]]
                                set point [$pointIter NextPoint $::gStatus]
                            }
                        }
                        if {[llength $pointsJson] >= 2} {
                            write_json_line $::gGraphicsFile [json::write object \
                                kind [jstr "cg-poly"] \
                                page [jstr $pageName] \
                                closed [jbool $closed] \
                                points [json::write array {*}$pointsJson]]
                        }
                    }
                }
            }
            } graphicError]} {
                # One unsupported graphic must not abort the rest of the page.
                write_json_line $::gErrorsFile [json::write object \
                    kind [jstr "comment-graphic"] page [jstr $pageName] message [jstr $graphicError]]
            }
            set graphic [$commentIter NextCommentGraphic $::gStatus]
        }
        delete_DboPageCommentGraphicsIter $commentIter
    } commentGraphicsError]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "comment-graphics"] page [jstr $pageName] message [jstr $commentGraphicsError]]
    }
}

proc process_page {page pageNumber} {
    set pageName [get_string $page GetName]
    # Read comment text using the same Dbo interfaces as Cadence capFindAndReplace.
    # Do not call SetText/MarkModified or associate a note by proximity alone.
    if {[catch {
        set commentIter [$page NewCommentGraphicsIter $::gStatus]
        set graphic [$commentIter NextCommentGraphic $::gStatus]
        while {$graphic ne $::gNull} {
            set comment [DboGraphicInstanceToDboGraphicCommentTextInst $graphic]
            if {$comment ne $::gNull} {
                set definition [$comment GetDboCommentText]
                if {$definition ne $::gNull} {
                    set text [get_string $definition GetText]
                    if {$text ne ""} {
                        write_json_line $::gAnnotationsFile [json::write object \
                            text [jstr $text] page [jstr $pageName] source [jstr "cadence-comment"] \
                            evidence [jstr "Capture comment text; net name association required"]]
                    }
                }
            }
            set graphic [$commentIter NextCommentGraphic $::gStatus]
        }
        delete_DboPageCommentGraphicsIter $commentIter
    } commentError]} {
        write_json_line $::gErrorsFile [json::write object kind [jstr "annotation"] page [jstr $pageName] message [jstr $commentError]]
    }
    set partCount 0
    set wireCount 0
    set pageNetCount 0
    catch {set partCount [$page GetPartInstCount $::gStatus]}
    catch {set wireCount [$page GetWireCount $::gStatus]}
    catch {set pageNetCount [$page GetNetCount $::gStatus]}

    # Page paper geometry. Raw sizes are 1/1000 of the paper unit; the reader
    # converts them to DBO coordinates using isMetric/docUnitsPerInch.
    set pageWidth 0
    set pageHeight 0
    set isMetric 0
    set docUnitsPerInch 0
    catch {set pageWidth [$page GetPageWidth]}
    catch {set pageHeight [$page GetPageHeight]}
    catch {set isMetric [$page GetIsMetric]}
    catch {set docUnitsPerInch [$page GetDocUnitsPerInch]}
    set titlePageName ""
    set titlePageNumber 0
    set titleDesignName ""
    set titleSchematicName ""
    set titlePageSize ""
    set pageModifyDate 0
    set pageCreateDate 0
    catch {
        set titleIter [$page NewTitleBlocksIter $::gStatus]
        set title [$titleIter NextTitleBlock $::gStatus]
        if {$title ne $::gNull} {
            set titlePageName [get_title_string $title GetPageName]
            set titleDesignName [get_title_string $title GetDesignName]
            set titleSchematicName [get_title_string $title GetSchematicName]
            set titlePageSize [get_title_string $title GetPageSize]
            catch {set titlePageNumber [$title GetPageNumber $::gStatus]}
            catch {set pageModifyDate [$title GetPageModifyDate $::gStatus]}
            catch {set pageCreateDate [$title GetPageCreateDate $::gStatus]}
        }
        delete_DboPageTitleBlocksIter $titleIter
    }

    # Grid reference labels around the page border (OrCAD style A/B/C + 1/2/3).
    set horizontalLabelCount 0
    set verticalLabelCount 0
    set horizontalLabelIsChar 0
    set verticalLabelIsChar 0
    catch {set horizontalLabelCount [$page GetHorizontalLabelCount $::gStatus]}
    catch {set verticalLabelCount [$page GetVerticalLabelCount $::gStatus]}
    catch {set horizontalLabelIsChar [$page GetHorizontalLabelIsChar $::gStatus]}
    catch {set verticalLabelIsChar [$page GetVerticalLabelIsChar $::gStatus]}

    write_json_line $::gPagesFile [json::write object \
        pageKey [jstr $pageName] \
        name [jstr $pageName] \
        number $pageNumber \
        partCount $partCount \
        wireCount $wireCount \
        netCount $pageNetCount \
        pageWidthRaw $pageWidth \
        pageHeightRaw $pageHeight \
        isMetric [jbool $isMetric] \
        docUnitsPerInch $docUnitsPerInch \
        titlePageName [jstr $titlePageName] \
        titlePageNumber $titlePageNumber \
        titleDesignName [jstr $titleDesignName] \
        titleSchematicName [jstr $titleSchematicName] \
        titlePageSize [jstr $titlePageSize] \
        pageModifyDate $pageModifyDate \
        pageCreateDate $pageCreateDate \
        horizontalLabelCount $horizontalLabelCount \
        verticalLabelCount $verticalLabelCount \
        horizontalLabelIsChar [jbool $horizontalLabelIsChar] \
        verticalLabelIsChar [jbool $verticalLabelIsChar]]

    export_page_graphics $page $pageName

    set partIter [$page NewPartInstsIter $::gStatus]
    set part [$partIter NextPartInst $::gStatus]
    while {$part ne $::gNull} {
        incr ::gComponentCount
        set refDes [get_string $part GetReference]
        set value [get_string $part GetPartValue]
        set partNumber [get_effective_prop $part "Part Number"]
        if {$partNumber eq ""} {
            set partNumber [get_effective_prop $part "MPN"]
        }
        if {$partNumber eq ""} {
            set partNumber [get_effective_prop $part "IPN"]
        }

        set footprint [get_effective_prop $part "PCB Footprint"]
        set description [get_effective_prop $part "Description"]
        set partType [get_effective_prop $part "Part Type"]
        set sourceLibrary [get_effective_prop $part "Source Library"]
        set sourcePart [get_effective_prop $part "Source Part"]
        set occurrencePath [get_occurrence_path $part $::gRootOccurrence]

        set properties [dict create]
        if {[catch {
            set propIter [$part NewEffectivePropsIter $::gStatus]
            set propName [DboTclHelper_sMakeCString]
            set propValue [DboTclHelper_sMakeCString]
            set propType [DboTclHelper_sMakeDboValueType]
            set propEditable [DboTclHelper_sMakeInt]
            set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
            while {[$propStatus OK] == 1} {
                set name [DboTclHelper_sGetConstCharPtr $propName]
                set text [DboTclHelper_sGetConstCharPtr $propValue]
                if {$name ne ""} {
                    dict set properties $name $text
                }
                set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
            }
        } error]} {
            write_json_line $::gErrorsFile [json::write object \
                kind [jstr "properties"] \
                component [jstr $refDes] \
                message [jstr $error]]
        }

        set propPairs [list]
        dict for {name text} $properties {
            lappend propPairs $name [jstr $text]
        }
        set propertiesJson [json::write object {*}$propPairs]

        set pinCount 0
        catch {set pinCount [$part GetPinCount $::gStatus]}
        set rotation 0
        catch {set rotation [$part GetRotation $::gStatus]}
        set mirror 0
        catch {set mirror [$part GetMirror $::gStatus]}

        set isIc 0
        if {$pinCount >= 8 && [regexp -nocase {^(U|IC|SOC|MCU|DSP|FPGA|CPU|ASIC)} $refDes]} {
            set isIc 1
        }

        set componentKey "$pageName|$refDes|$occurrencePath"
        # Bounding box in page coordinates, used by the schematic viewer.
        set bboxX1 [get_point_x $part]
        set bboxY1 [get_point_y $part]
        set bboxX2 $bboxX1
        set bboxY2 $bboxY1
        catch {
            set bbox [$part GetOffsetBoundingBox $::gStatus]
            set topLeft [DboTclHelper_sGetCRectTopLeft $bbox]
            set bottomRight [DboTclHelper_sGetCRectBottomRight $bbox]
            set bboxX1 [DboTclHelper_sGetCPointX $topLeft]
            set bboxY1 [DboTclHelper_sGetCPointY $topLeft]
            set bboxX2 [DboTclHelper_sGetCPointX $bottomRight]
            set bboxY2 [DboTclHelper_sGetCPointY $bottomRight]
        }
        write_json_line $::gComponentsFile [json::write object \
            componentKey [jstr $componentKey] \
            refDes [jstr $refDes] \
            value [jstr $value] \
            partNumber [jstr $partNumber] \
            footprint [jstr $footprint] \
            description [jstr $description] \
            partType [jstr $partType] \
            sourceLibrary [jstr $sourceLibrary] \
            sourcePart [jstr $sourcePart] \
            page [jstr $pageName] \
            occurrencePath [jstr $occurrencePath] \
            pinCount $pinCount \
            isIc [jbool $isIc] \
            locationX [get_point_x $part] \
            locationY [get_point_y $part] \
            rotation $rotation \
            mirrored [jbool $mirror] \
            bboxX1 $bboxX1 \
            bboxY1 $bboxY1 \
            bboxX2 $bboxX2 \
            bboxY2 $bboxY2 \
            properties $propertiesJson]

        for {set pinIndex 0} {$pinIndex < $pinCount} {incr pinIndex} {
            if {[catch {
                set pin [$part GetPin $pinIndex $::gStatus]
                if {$pin eq $::gNull} {
                    continue
                }

                incr ::gPinCount
                set pinNumber [get_string $pin GetPinNumber]
                set pinName [get_string $pin GetPinName]
                set pinTypeCode 0
                catch {set pinTypeCode [$pin GetPinType $::gStatus]}
                set isNoConnect 0
                catch {set isNoConnect [$pin GetIsNoConnect $::gStatus]}

                set netKey ""
                set netName ""
                set net [$pin GetNet $::gStatus]
                if {$net ne $::gNull} {
                    set netId [$net GetId $::gStatus]
                    set netKey "net_$netId"
                    set netName [get_string $net GetNetName]
                    if {$netName eq ""} {
                        set netName [get_string $net GetName]
                    }
                    if {$netName eq ""} {
                        set netName $netKey
                    }
                }

                write_json_line $::gPinsFile [json::write object \
                    pinKey [jstr "$componentKey|$pinNumber|$pinName|$pinIndex"] \
                    componentKey [jstr $componentKey] \
                    refDes [jstr $refDes] \
                    page [jstr $pageName] \
                    pinIndex $pinIndex \
                    pinNumber [jstr $pinNumber] \
                    pinName [jstr $pinName] \
                    pinTypeCode $pinTypeCode \
                    pinType [jstr "TYPE_$pinTypeCode"] \
                    netKey [jstr $netKey] \
                    netName [jstr $netName] \
                    isNoConnect [jbool $isNoConnect]]
            } error]} {
                write_json_line $::gErrorsFile [json::write object \
                    kind [jstr "pin"] \
                    component [jstr $refDes] \
                    pinIndex $pinIndex \
                    message [jstr $error]]
            }
        }

        set part [$partIter NextPartInst $::gStatus]
    }
    delete_DboPagePartInstsIter $partIter

    if {[catch {
        DboPageNetsIter netIter $page $::IterDefs_ALL
        set net [netIter NextNet $::gStatus]
        while {$net ne $::gNull} {
            incr ::gNetCount
            set netId [$net GetId $::gStatus]
            set netKey "net_$netId"
            set name [get_string $net GetName]
            set netName [get_string $net GetNetName]
            set displayName $netName
            if {$displayName eq ""} {
                set displayName $name
            }
            if {$displayName eq ""} {
                set displayName $netKey
            }

            set aliases [get_net_aliases $net]
            set aliasJson [list]
            foreach alias $aliases {
                lappend aliasJson [jstr $alias]
            }

            set members [get_net_members $net $pageName]
            set power [is_power_net $displayName]
            set ground [is_ground_net $displayName]
            set propertiesJson [get_object_properties $net]

            write_json_line $::gNetsFile [json::write object \
                netKey [jstr $netKey] \
                sourceNetId $netId \
                name [jstr $name] \
                netName [jstr $netName] \
                displayName [jstr $displayName] \
                page [jstr $pageName] \
                aliases [json::write array {*}$aliasJson] \
                properties $propertiesJson \
                isPower [jbool $power] \
                isGround [jbool $ground] \
                pinCount [llength $members] \
                members [json::write array {*}$members]]

            set net [netIter NextNet $::gStatus]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "net"] \
            page [jstr $pageName] \
            message [jstr $error]]
    }
}

if {[catch {
    set session [DboTclHelper_sCreateSession]
    set designPath [DboTclHelper_sMakeCString $gDsn]
    set design [$session GetDesignAndSchematics $designPath $gStatus]
} openError]} {
    puts stderr "Unable to open design: $openError"
    close $gDesignFile
    close $gPagesFile
    close $gComponentsFile
    close $gPinsFile
    close $gNetsFile
    close $gErrorsFile
    close $gAnnotationsFile
    close $gGraphicsFile
    exit 3
}

if {$design eq $gNull} {
    puts stderr "Design object is NULL: $gDsn"
    close $gDesignFile
    close $gPagesFile
    close $gComponentsFile
    close $gPinsFile
    close $gNetsFile
    close $gErrorsFile
    close $gAnnotationsFile
    close $gGraphicsFile
    exit 3
}

set designName [get_string $design GetName]
set gRootOccurrence $gNull
catch {set gRootOccurrence [$design GetRootOccurrence $gStatus]}

puts "DESIGN: $designName"
puts "SOURCE: $gDsn"

set viewIter [$design NewViewsIter $gStatus $::IterDefs_SCHEMATICS]
set view [$viewIter NextView $gStatus]
while {$view ne $gNull} {
    set schematic [DboViewToDboSchematic $view]
    set schematicName [get_string $schematic GetName]
    set pageIter [$schematic NewPagesIter $gStatus]
    set page [$pageIter NextPage $gStatus]
    set pageNumber 0
    while {$page ne $gNull} {
        incr pageNumber
        incr gPageCount
        if {[catch {
            process_page $page $pageNumber
        } pageError]} {
            write_json_line $::gErrorsFile [json::write object \
                kind [jstr "page"] \
                pageNumber $pageNumber \
                message [jstr $pageError]]
        }
        set page [$pageIter NextPage $gStatus]
    }
    delete_DboSchematicPagesIter $pageIter
    set view [$viewIter NextView $gStatus]
}
delete_DboLibViewsIter $viewIter

write_json_line $gDesignFile [json::write object \
    schemaVersion [jstr "sch-data/raw/1.0"] \
    name [jstr $designName] \
    sourceFile [jstr $gDsn] \
    cadenceVersion [jstr "17.4"] \
    generatedAt [jstr [clock format [clock seconds] -format "%Y-%m-%dT%H:%M:%S%z"]] \
    pageCount $gPageCount \
    componentCount $gComponentCount \
    pinCount $gPinCount \
    netCount $gNetCount]

set summaryFile [open [file join $gOut summary.json] w]
write_json_line $summaryFile [json::write object \
    pageCount $gPageCount \
    componentCount $gComponentCount \
    pinCount $gPinCount \
    netCount $gNetCount]
close $summaryFile

puts "COUNTS: pages=$gPageCount components=$gComponentCount pins=$gPinCount nets=$gNetCount"
puts "DONE"

close $gDesignFile
close $gPagesFile
close $gComponentsFile
close $gPinsFile
close $gNetsFile
close $gErrorsFile
close $gAnnotationsFile
close $gGraphicsFile

DboTclHelper_sReleaseAllCreatedPtrs
exit 0
