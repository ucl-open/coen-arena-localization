from typing import Literal, Dict
from pydantic import Field

from coen_rigs.core.rig import Rig

from ucl_open_coen_arena_localization import __semver__


class UclOpenCoenArenaLocalizationRig(Rig):
    version: Literal[__semver__] = __semver__
    ...